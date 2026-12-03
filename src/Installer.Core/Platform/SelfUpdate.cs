using System.ComponentModel;
using System.Diagnostics;
using Installer.Core.Errors;
using Installer.Core.Install;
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
    public TimeSpan RetryFor { get; init; } = TimeSpan.FromSeconds(10);
    public Action<Exception>? Log { get; init; }

    public string InstalledExe => Path.Combine(InstallDir, ClientInstall.ExeName);

    public static UpdateHost Real(Action<Exception> log)
    {
        var dir = ClientInstall.DefaultInstallDir;
        return new(dir,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SecureInstaller", "update"),
            psi => { using var _ = Process.Start(psi); },
            () => RunsFrom(Path.Combine(dir, ClientInstall.ExeName)),
            (pid, wait) =>
            {
                try { using var p = Process.GetProcessById(pid); return p.WaitForExit((int)wait.TotalMilliseconds); }
                catch (Exception) { return true; }   // gone; one that cannot be opened is still found by OtherInstance
            }) { Log = log };
    }

    static bool RunsFrom(string exe)
    {
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
            using (p)
            {
                if (p.Id == Environment.ProcessId) continue;
                try { if (string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase)) return true; }
                catch (InvalidOperationException) { }   // it has just exited
                catch (Win32Exception) { return true; }   // unreadable: take it for one of ours
            }
        return false;
    }
}

/// <summary>Server mode: the installed program takes a newer signed release before the login.
/// update\&lt;version&gt; holds the unpacked release and, once it is complete, the marker "pending" (version, number of starts), which stays
/// until every file is in place. The staged exe itself replaces the installed files one by one (the exe last), so tools\BCU,
/// server.json and files outside the release stay. Any start that finds the marker goes on with it.</summary>
public static class SelfUpdate
{
    public const string ApplyArg = "--apply-update", FailedArg = "--update-failed", Marker = "pending";
    /// <summary>Automatic starts of one staged version; after them only "Thử lại" starts it, so a release that cannot be applied never loops.</summary>
    public const int MaxAttempts = 2;

    public sealed record Pending(string Dir, string Version, int Attempts);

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

    /// <summary>Downloads (resumable), checks SHA-256 and size, and only then unpacks into update\&lt;version&gt; and writes the marker.</summary>
    public static async Task<string> StageAsync(HttpClient http, AppRelease r, UpdateHost host, IProgress<long>? progress, CancellationToken ct)
    {
        if (!r.IsWellFormed) throw new PackageCorruptException(Strings.PackageCorrupt);
        var root = host.UpdateRoot;
        SecureDirectory.CreateProtected(root, SecureDirectory.IsElevated());
        foreach (var old in Directory.GetFiles(root).Where(f => !Path.GetFileName(f).StartsWith(r.Sha256, StringComparison.OrdinalIgnoreCase)))
            try { File.Delete(old); } catch { }   // the partial download of an earlier release
        var zip = await ResumableDownload.FetchAsync(http, "api/app/package/" + r.Version, root, r.Sha256, r.Size, progress, ct).ConfigureAwait(false);
        if (new FileInfo(zip).Length != r.Size)
        {
            File.Delete(zip);
            throw new PackageCorruptException(Strings.PackageCorrupt);
        }

        var staged = Path.Combine(root, r.Version);
        if (Directory.Exists(staged)) Directory.Delete(staged, true);
        SecureDirectory.CreateProtected(staged, SecureDirectory.IsElevated());
        try
        {
            InstallService.ExtractZip(zip, staged, ct);
            var exe = Path.Combine(ProgramDir(staged), ClientInstall.ExeName);
            // a program of another version would be offered again after every update
            if (!File.Exists(exe) || host.Version(exe) is not { } v || ClientInstall.CompareVersions(v, r.Version) != 0)
                throw new UserMessageException(string.Format(Strings.UpdateWrongVersion, r.Version));
            WriteMarker(staged, r.Version, 0);
        }
        catch
        {
            try { Directory.Delete(staged, true); } catch { }
            throw;
        }
        try { File.Delete(zip); } catch { }
        return staged;
    }

    static void WriteMarker(string staged, string version, int attempts) =>
        AtomicCopy.Write(Path.Combine(staged, Marker), System.Text.Encoding.UTF8.GetBytes(version + "\n" + attempts));

    /// <summary>The marker of a staged folder, or null when it does not belong to that folder.</summary>
    static Pending? ReadMarker(string staged)
    {
        try
        {
            var l = File.ReadAllLines(Path.Combine(staged, Marker));
            if (!AppRelease.IsValidVersion(l[0]) || l[0] != Path.GetFileName(staged)) return null;
            return new(staged, l[0], l.Length > 1 && int.TryParse(l[1], out var n) ? n : MaxAttempts);
        }
        catch (Exception) { return null; }
    }

    /// <summary>The update waiting to be applied. Removes staged folders without a marker or not newer than the installed program; with
    /// nothing pending, also the "*.new" leftovers of the install folder. A folder others can write to is ignored.
    /// Throws TimeoutException while another process installs or applies: its files are left alone.</summary>
    public static Pending? FindPending(UpdateHost host)
    {
        using var held = AtomicCopy.AcquireLock(host.LockName, TimeSpan.Zero) ?? throw new TimeoutException("update: the install lock is busy.");
        var elevated = SecureDirectory.IsElevated();
        var dirs = SecureDirectory.VerifyChain(host.UpdateRoot, elevated) ? Directory.GetDirectories(host.UpdateRoot) : Array.Empty<string>();
        Pending? found = null;
        foreach (var d in dirs)
            if (SecureDirectory.VerifyChain(d, elevated) && ReadMarker(d) is { } p && IsNewer(d, host)
                && (found is null || ClientInstall.CompareVersions(p.Version, found.Version) > 0)) found = p;
        foreach (var d in dirs.Where(d => d != found?.Dir)) Discard(d);
        if (found is null) AtomicCopy.DeleteLeftovers(host.InstallDir);
        return found;
    }

    static void Discard(string staged)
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
    public static void StartApply(Pending p, UpdateHost host)
    {
        WriteMarker(p.Dir, p.Version, p.Attempts + 1);
        var dir = ProgramDir(p.Dir);
        var psi = new ProcessStartInfo(Path.Combine(dir, ClientInstall.ExeName)) { UseShellExecute = false, WorkingDirectory = dir };
        foreach (var a in new[] { ApplyArg, p.Dir, host.InstallDir, Environment.ProcessId.ToString() }) psi.ArgumentList.Add(a);
        host.Start(psi);
    }

    /// <summary>The whole "--apply-update stagedDir installDir pid" process (elevated, no window). It only ever writes to the real install
    /// folder, from a marked folder of the real update folder that holds this very exe, and only a newer version; anything else is
    /// refused without touching or starting a thing. Exit code 0 = the installed program is up to date and started.</summary>
    public static int RunApply(string[] args, string selfExe, UpdateHost host)
    {
        try
        {
            if (Validate(args, selfExe, host) is not { } p) throw new InvalidDataException("--apply-update: arguments refused.");
            bool ok;
            try { ok = WaitAndApply(p, int.Parse(args[3]), host); }
            catch (Exception ex) { Log(host, ex); ok = false; }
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
        if (args.Length != 4 || args[0] != ApplyArg || !int.TryParse(args[3], out var pid) || pid <= 0) return null;
        if (!ClientInstall.IsInstalledCopy(args[2], host.InstallDir)) return null;
        SafePath.EnsureNoReparseAncestors(host.InstallDir);
        var staged = Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[1]));
        if (Path.GetDirectoryName(staged) is not { } parent || !ClientInstall.IsInstalledCopy(parent, host.UpdateRoot)) return null;
        if (!SecureDirectory.VerifyChain(staged, SecureDirectory.IsElevated())) return null;
        if (!string.Equals(Path.GetFullPath(selfExe), Path.Combine(ProgramDir(staged), ClientInstall.ExeName), StringComparison.OrdinalIgnoreCase)) return null;
        return ReadMarker(staged);
    }

    static bool WaitAndApply(Pending p, int pid, UpdateHost host)
    {
        if (!host.WaitExit(pid, host.ExitWait)) throw new TimeoutException("update: the old program did not exit.");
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
                if (host.OtherInstance()) throw new IOException("update: another SecureInstaller window is open.");
                Apply(p.Dir, host.InstallDir);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && sw.Elapsed < host.RetryFor) { }
        }
    }

    /// <summary>Replaces the program files (the allow-list of ClientInstall) file by file, the exe last, then removes the marker.
    /// Every target is tested for writing first, so a file in use leaves all of them as they were. Throws on failure, the marker stays.</summary>
    public static void Apply(string stagedDir, string installDir)
    {
        var files = ClientInstall.ProgramFiles(ProgramDir(stagedDir), installDir, serverJson: false);
        foreach (var must in ClientInstall.RequiredFiles.Select(f => Path.Combine(installDir, f)))
            if (!File.Exists(must) && !files.Any(f => f.Target == must)) throw new FileNotFoundException("Incomplete program, not updated: " + must);
        foreach (var (_, target) in files.Where(f => File.Exists(f.Target)))
        {
            File.SetAttributes(target, FileAttributes.Normal);
            using var _ = new FileStream(target, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        AtomicCopy.Replace(files);
        RemoveMarker(stagedDir);
    }

    /// <summary>Best effort: a marker that stays is not newer than the installed program, so the next start drops it.</summary>
    static void RemoveMarker(string staged) { try { File.Delete(Path.Combine(staged, Marker)); } catch { } }
}
