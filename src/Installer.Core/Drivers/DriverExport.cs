using System.Text;
using System.Text.RegularExpressions;
using Installer.Core.Errors;
using Installer.Core.Install;
using Installer.Core.Logging;
using Installer.Core.Platform;
using Installer.Core.Repository;
using Installer.Core.Scanning;

namespace Installer.Core.Drivers;

public enum DriverExportState { Done, Failed, Cancelled }

/// <summary>Message: for the user. Folder: where the driver now is, only when Done.</summary>
public record DriverExportResult(string PackageId, string Name, DriverExportState State, string Message, string? Folder = null);

/// <summary>Copies vault drivers to a folder (usually a USB stick) for another PC: "Driver may in\&lt;model&gt;", each with CAI-DRIVER.cmd, and the guide
/// beside them. A driver is checked and unpacked in the protected workspace first, copied into "&lt;package id&gt;.part" and renamed when complete, so
/// only a whole driver ever carries its real name. Only packages with a Catalog.Drivers entry leave the vault.</summary>
/// <param name="protectedRoots">Folders never written into: the program folder, the vault root and its "vault" folder. One that is a drive root
/// is skipped (a program at the top of the stick must not block the whole stick), so pass its "vault" folder too.</param>
public sealed class DriverExport(IRepositorySource repo, Func<TempWorkspace> workspace, IReadOnlyList<string> protectedRoots)
{
    public const string Action = "driver-export";
    public const string FolderName = "Driver may in";
    public const string InstallerName = "CAI-DRIVER.cmd";
    const string PartSuffix = ".part", OldSuffix = ".old";
    /// <summary>Space a file may take beyond its length (cluster size of a big exFAT stick).</summary>
    const long FileSlack = 128 * 1024;

    static readonly Regex DriverId = new("^" + DriverIds.Prefix + "[0-9a-f]{12}$", RegexOptions.CultureInvariant);
    static readonly Regex PlainName = new(@"^[\w .()-]+$", RegexOptions.ECMAScript);
    static readonly Regex DeviceName = new(@"^(CON|PRN|AUX|NUL|(COM|LPT)[0-9¹²³])\s*(\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Free bytes of the drive holding a path; null = unknown, then only a real "disk full" stops the copy.</summary>
    public Func<string, long?> FreeBytes { get; init; } = path =>
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace; }
        catch (Exception) { return null; }
    };

    /// <summary>One result per distinct id, in order. Runs off the calling thread and never throws for a driver, the target or a cancel.</summary>
    public Task<List<DriverExportResult>> ExportAsync(IReadOnlyList<string> packageIds, string target, string user, HardwareInfo hw,
        IProgress<InstallProgress> progress, CancellationToken ct) => Task.Run(() => RunAsync(packageIds.Distinct().ToList(), target, user, hw, progress, ct));

    async Task<List<DriverExportResult>> RunAsync(List<string> ids, string target, string user, HardwareInfo hw, IProgress<InstallProgress> progress, CancellationToken ct)
    {
        var results = new List<DriverExportResult>();
        var refused = CheckTarget(target, out var baseDir);
        var newBase = refused is null && !Directory.Exists(baseDir);
        if (refused is null)
        {
            SweepParts(baseDir);
            // Packed sizes, the least the new folders need; each driver's real size is checked once it is unpacked.
            var need = ids.Select(Find).Where(f => f != null && Owned(baseDir, f.Value.Driver) is null).Sum(f => f!.Value.Package.BlobSize);
            if (FreeBytes(baseDir) is { } free && free < need) refused = NeedText(need, free);
        }
        for (var i = 0; i < ids.Count; i++)
        {
            var found = Find(ids[i]);
            var name = found?.Driver.Name ?? ids[i];
            var r = found is null ? new(ids[i], name, DriverExportState.Failed, Strings.DriverExportNotDriver)
                : refused != null ? new(ids[i], name, DriverExportState.Failed, refused)
                : ct.IsCancellationRequested ? new(ids[i], name, DriverExportState.Cancelled, Strings.DriverExportCancelled)
                : await OneAsync(found.Value.Driver, found.Value.Package, target, baseDir, new Steps(progress, i, ids.Count, name), ct).ConfigureAwait(false);
            results.Add(r);
            if (r.State == DriverExportState.Cancelled) continue;   // nothing left the vault
            try
            {
                repo.WriteLog(new LogEntry(DateTimeOffset.Now, user, hw.Hostname, hw.BiosSerial, Action, ids[i], found?.Package.Version,
                    r.State == DriverExportState.Done ? "Success" : "Failed", null, r.Message));
            }
            catch (Exception) { }
        }
        if (newBase && results.All(r => r.State != DriverExportState.Done))
            try
            {
                if (Directory.EnumerateFileSystemEntries(baseDir).All(e => Path.GetFileName(e) == DriverGuide.FileName)) Directory.Delete(baseDir, true);
            }
            catch (Exception) { }
        return results;
    }

    sealed class Steps(IProgress<InstallProgress> to, int index, int count, string name)
    {
        public void Report(double part) =>
            // the only driver being fetched: no percent to show yet, the bar just moves
            to.Report(new InstallProgress(count == 1 && part == 0 ? null : (int)((index + part) * 100 / count), string.Format(Strings.DriverExportStep, index + 1, count, name)));
    }

    (DriverInfo Driver, Model.PackageEntry Package)? Find(string id) =>
        DriverId.IsMatch(id) && repo.Catalog.Drivers?.FirstOrDefault(d => d.PackageId == id) is { } d
            && repo.Catalog.Packages.FirstOrDefault(p => p.Id == id) is { } p ? (d, p) : null;

    /// <summary>Null when drivers may be written there, else the reason.</summary>
    string? CheckTarget(string target, out string baseDir)
    {
        baseDir = "";
        if (!Directory.Exists(target)) return Strings.DriverExportGone;
        try
        {
            SafePath.EnsureNoReparseAncestors(target);
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
            baseDir = Path.GetFileName(full).Equals(FolderName, StringComparison.OrdinalIgnoreCase) ? full : Path.Combine(full, FolderName);
            SafePath.EnsureNoReparseAncestors(baseDir);
            return protectedRoots.Any(r => Inside(full, r)) ? Strings.DriverExportInProgram : null;
        }
        catch (UnsafePathException) { return Strings.DriverExportUnsafe; }
    }

    static bool Inside(string full, string root)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        return !root.EndsWith(Path.DirectorySeparatorChar)   // a drive root keeps its separator
            && (full + Path.DirectorySeparatorChar).StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    async Task<DriverExportResult> OneAsync(DriverInfo drv, Model.PackageEntry pkg, string target, string baseDir, Steps steps, CancellationToken ct)
    {
        DriverExportResult Fail(string why) => new(pkg.Id, drv.Name, DriverExportState.Failed, why);
        var part = Path.Combine(baseDir, pkg.Id + PartSuffix);
        TempWorkspace? ws = null;
        var writing = true;
        try
        {
            steps.Report(0);
            // The folder first: a missing or read-only stick is found before the driver is fetched and unpacked.
            if (!Directory.Exists(target)) return Fail(Strings.DriverExportGone);
            SafePath.EnsureNoReparseAncestors(part);
            if (!TempWorkspace.TryDelete(part, false)) throw new IOException("leftover " + part);
            Directory.CreateDirectory(part);

            writing = false;
            ws = workspace();
            // The encrypted copy, the zip and the unpacked files pass through the workspace.
            if (FreeBytes(ws.Path) < 4 * pkg.BlobSize) return Fail(Strings.DriverExportSystemFull);
            if (!await InstallService.ExtractAsync(repo, pkg, ws, new Progress<InstallProgress>(), ct).ConfigureAwait(false)) return Fail(Strings.PackageCorrupt);
            var src = new DirectoryInfo(Path.Combine(ws.Path, "pkg", "installer"));
            var files = src.Exists ? src.EnumerateFiles("*", SearchOption.AllDirectories).Select(f => (Rel: Path.GetRelativePath(src.FullName, f.FullName), f.Length)).ToList() : new();
            if (!files.Any(f => f.Rel.EndsWith(".inf", StringComparison.OrdinalIgnoreCase) && Path.GetFileName(f.Rel) == f.Rel)) return Fail(Strings.PackageCorrupt);

            writing = true;
            if (!Directory.Exists(part)) return Fail(Strings.DriverExportGone);   // pulled out meanwhile: never recreate the path
            var total = files.Sum(f => f.Length);
            var need = total + FileSlack * (files.Count + 2);
            if (FreeBytes(baseDir) is { } free && free < need) return Fail(NeedText(need, free));
            var dest = Owned(baseDir, drv) ?? Candidates(baseDir, drv).First(d => !Directory.Exists(d) && !File.Exists(d));
            // Explorer, cmd and pnputil on the other PC stop at 259 characters.
            if (files.Any(f => Path.Combine(dest, f.Rel).Length >= 260)) return Fail(Strings.DriverExportLongPath);

            long done = 0;
            var buf = new byte[1 << 20];
            foreach (var (rel, _) in files)
            {
                var to = Path.Combine(part, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                using var i = new FileStream(Path.Combine(src.FullName, rel), FileMode.Open, FileAccess.Read, FileShare.Read);
                using var o = new FileStream(to, FileMode.Create, FileAccess.Write, FileShare.None);
                for (int n; (n = i.Read(buf)) > 0;)
                {
                    ct.ThrowIfCancellationRequested();
                    o.Write(buf, 0, n);
                    steps.Report(0.95 * (done += n) / total);
                }
                o.Flush(true);
            }
            var guide = Path.Combine(baseDir, DriverGuide.FileName);
            SafePath.EnsureNoReparseAncestors(guide);
            DriverGuide.Save(guide);
            AtomicCopy.Write(Path.Combine(part, InstallerName), Encoding.ASCII.GetBytes(InstallScript(pkg.Id, pkg.InstallerFile)));   // last: an unfinished copy cannot be started
            ct.ThrowIfCancellationRequested();
            Swap(part, dest, Path.Combine(baseDir, pkg.Id + OldSuffix), files.Select(f => f.Rel).ToList());
            steps.Report(1);
            return new(pkg.Id, drv.Name, DriverExportState.Done, string.Format(Strings.DriverExportDone, dest), dest);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return new(pkg.Id, drv.Name, DriverExportState.Cancelled, Strings.DriverExportCancelled); }
        catch (Exception ex) { return Fail(Reason(ex, writing, target)); }
        finally
        {
            try { ws?.Dispose(); } catch (Exception) { }
            TempWorkspace.TryDelete(part, false);   // gone already after the rename
        }
    }

    /// <summary>writing: the failure came from the target, not from the vault, the server or this PC's workspace.</summary>
    internal static string Reason(Exception ex, bool writing, string target)
    {
        var code = ex is IOException ? ex.HResult & 0xFFFF : 0;
        var full = code is 112 or 39;   // ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL
        if (!writing) return full ? Strings.DriverExportSystemFull : ex is OperationCanceledException ? Strings.ServerUnreachable : ErrorText.ForUser(ex);
        if (!Directory.Exists(target)) return Strings.DriverExportGone;
        return ex switch
        {
            UserMessageException => ex.Message,
            UnsafePathException => Strings.DriverExportUnsafe,
            _ when full => Strings.DriverExportFull,
            _ when code == 19 || ex is UnauthorizedAccessException => Strings.DriverExportReadOnly,   // ERROR_WRITE_PROTECT
            _ => Strings.DriverExportWriteFailed,
        };
    }

    static string NeedText(long need, long free) => string.Format(Strings.DriverExportFullNeed, (need + (1 << 20) - 1) >> 20, free >> 20);

    // ---- folder names ----

    /// <summary>A folder name every Windows file system takes, safe on a cmd.exe command line too, at most 60 characters.</summary>
    internal static string SafeName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var s = string.Concat(name.Select(c => bad.Contains(c) || char.IsControl(c) || char.IsSurrogate(c) || "%&()^!".Contains(c) ? ' ' : c));
        s = string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        s = (s.Length > 60 ? s[..60] : s).Trim().TrimEnd('.', ' ');
        return s.Length == 0 ? "Driver" : DeviceName.IsMatch(s) ? "Driver " + s : s;
    }

    /// <summary>"HP M12a", "HP M12a - 2", …: a name may be taken by another driver of the same model or by a folder that is not ours.</summary>
    static IEnumerable<string> Candidates(string baseDir, DriverInfo drv) =>
        Enumerable.Range(1, 1000).Select(i => Path.Combine(baseDir, SafeName(drv.Name) + (i == 1 ? "" : $" - {i}")));

    /// <summary>The earlier export of this driver: the folder whose CAI-DRIVER.cmd names its package id. Anything else is foreign and never touched.</summary>
    static string? Owned(string baseDir, DriverInfo drv) => Candidates(baseDir, drv).Take(99).FirstOrDefault(dir =>
    {
        try { return Directory.Exists(dir) && !AtomicCopy.IsReparse(dir) && File.ReadLines(Path.Combine(dir, InstallerName)).Take(5).Contains(Marker(drv.PackageId)); }
        catch (Exception) { return false; }
    });

    static string Marker(string packageId) => "rem SecureInstaller " + packageId;

    /// <summary>Unfinished copies of a crash or of a stick pulled out, whichever driver they belong to.</summary>
    static void SweepParts(string baseDir)
    {
        try
        {
            if (!Directory.Exists(baseDir)) return;
            foreach (var d in Directory.GetDirectories(baseDir, "*" + PartSuffix))
                if (DriverId.IsMatch(Path.GetFileNameWithoutExtension(d))) TempWorkspace.TryDelete(d, false);
        }
        catch (Exception) { }
    }

    // ---- replacing the earlier export ----

    static void Swap(string part, string dest, string old, List<string> ours)
    {
        if (Directory.Exists(dest))
        {
            Tidy(old, dest, ours);   // a leftover of an earlier run
            try { Move(dest, old); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && Directory.Exists(dest))
            { throw new UserMessageException(string.Format(Strings.DriverExportBusy, Path.GetFileName(dest))); }
        }
        try { Move(part, dest); }
        catch
        {
            try { if (Directory.Exists(old) && !Directory.Exists(dest)) Directory.Move(old, dest); } catch (Exception) { }
            throw;
        }
        Tidy(old, dest, ours);
    }

    /// <summary>A virus scanner may hold a file just written for a moment, which blocks the rename of its folder.</summary>
    static void Move(string from, string to)
    {
        for (var n = 0; ; n++)
            try { Directory.Move(from, to); return; }
            catch (Exception ex) when (n < 10 && ex is IOException or UnauthorizedAccessException && Directory.Exists(from) && !Directory.Exists(to)) { Thread.Sleep(200); }
    }

    /// <summary>Deletes our files of the replaced copy and moves what the user had added into the new folder. Never through a link.
    /// CAI-DRIVER.cmd goes first: a copy that keeps it stays whole, one that lost files cannot be started.
    /// Never throws: the new copy is complete, and what could not go stays in "&lt;id&gt;.old" for the next export.</summary>
    internal static void Tidy(string old, string dest, List<string> ours)
    {
        if (!Directory.Exists(old)) return;
        var all = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        void Try(Action a) { try { a(); } catch (Exception) { } }
        void Delete(string f) => Try(() => { SafePath.EnsureNoReparseAncestors(f); File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); });
        var installer = Path.Combine(old, InstallerName);
        if (File.Exists(installer)) Delete(installer);
        if (File.Exists(installer)) return;
        foreach (var f in ours.Select(r => Path.Combine(old, r)).Where(File.Exists)) Delete(f);
        Try(() =>
        {
            SafePath.EnsureNoReparseAncestors(old);
            foreach (var f in Directory.GetFiles(old, "*", all).Where(f => !ours.Contains(Path.GetRelativePath(old, f), StringComparer.OrdinalIgnoreCase)))
                Try(() =>
                {
                    var to = Path.Combine(dest, Path.GetRelativePath(old, f));
                    while (File.Exists(to)) to += OldSuffix;
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Move(f, to);
                });
            // Only empty folders go; deepest first.
            foreach (var d in Directory.GetDirectories(old, "*", all).OrderByDescending(d => d.Length).Append(old)) Try(() => Directory.Delete(d));
        });
    }

    // ---- CAI-DRIVER.cmd ----

    /// <summary>Started by a double click on the other PC: asks for administrator rights, then hands every .inf beside it to Windows' own pnputil
    /// (one at a time, as Microsoft advises, for a usable exit code). Plain ASCII: cmd.exe shows accents only in some fonts and code pages.
    /// The restart goes through "cmd /s /c" in quotes because the usual "runas" command breaks on &amp; or ( in the path; the administrator's
    /// window may not see the file at all (a mapped or subst drive, a % in the path), then it says so and waits.</summary>
    /// <param name="mainInf">Sent last, as DriverInstaller does: its companion INFs are then in the driver store when the device installs.
    /// A name cmd.exe would garble is left out: plain alphabetical order, and every INF is still sent.</param>
    internal static string InstallScript(string packageId, string mainInf) => $"""
        @echo off
        {Marker(packageId)}
        setlocal DisableDelayedExpansion
        title Cai driver may in, may scan
        if "%~1"=="admin" goto run
        "%SystemRoot%\System32\fltmc.exe" >nul 2>&1 && goto run
        echo Windows se hoi quyen quan tri. Hay bam Yes.
        set "SI_SELF=%~f0"
        "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -Command "$q=[string][char]34; $f=$q+$env:SI_SELF+$q; Start-Process ($env:SystemRoot+'\System32\cmd.exe') ('/d /s /c '+$q+'if exist '+$f+' ('+$f+' admin) else (echo KHONG MO DUOC tep cai. Hay chep thu muc driver vao o C roi chay lai.& pause)'+$q) -Verb RunAs -ErrorAction Stop"
        if not errorlevel 1 exit /b 0
        echo.
        echo CHUA CAI: chua co quyen quan tri. Hay bam chuot phai tep nay, chon Run as administrator.
        pause
        exit /b 5

        :run
        set "SI_FOUND="
        set "SI_TAKEN="
        set "SI_FAIL="
        set "SI_REBOOT="
        set "SI_MAIN={(PlainName.IsMatch(mainInf) ? mainInf : "")}"
        echo Dang cai driver, hay doi...
        pushd "%~dp0" || goto none
        for %%F in (*.inf) do if /i "%%~xF"==".inf" if /i not "%%F"=="%SI_MAIN%" set "SI_INF=%%F"& call :one
        if defined SI_MAIN if exist "%SI_MAIN%" set "SI_INF=%SI_MAIN%"& call :one
        popd
        echo.
        if not defined SI_FOUND goto none
        if defined SI_FAIL goto failed
        if not defined SI_TAKEN goto waiting
        echo XONG. Hay rut cap USB cua may in hoac may scan roi cam lai.
        if defined SI_REBOOT echo CAN KHOI DONG LAI MAY thi driver moi chay.
        pause
        exit /b 0

        :waiting
        echo DA THEM DRIVER, nhung chua co thiet bi nao nhan. Hay bat nguon, rut cap USB roi cam lai. Neu van khong nhan: co the sai driver, hay bao quan tri.
        pause
        exit /b 0

        :one
        set "SI_FOUND=1"
        "%SystemRoot%\System32\pnputil.exe" /add-driver "%SI_INF%" /install
        set "SI_CODE=%errorlevel%"
        rem 259: da them driver, chua co thiet bi nao can; 3010: can khoi dong lai.
        if "%SI_CODE%"=="259" exit /b
        if "%SI_CODE%"=="3010" set "SI_REBOOT=1"
        if "%SI_CODE%"=="3010" set "SI_CODE=0"
        if "%SI_CODE%"=="0" set "SI_TAKEN=1"& exit /b
        set "SI_FAIL=%SI_CODE%"
        exit /b

        :failed
        echo CHUA CAI DUOC driver (ma %SI_FAIL%). Hay chup man hinh nay gui cho quan tri.
        pause
        exit /b %SI_FAIL%

        :none
        echo KHONG THAY TEP DRIVER. Hay chep lai ca thu muc roi thu lai.
        pause
        exit /b 2

        """.ReplaceLineEndings("\r\n");
}
