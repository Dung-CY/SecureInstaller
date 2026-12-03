using System.Diagnostics;
using Installer.Core.Server;

namespace Installer.Core.Platform;

/// <summary>Server mode: the program copies itself to Program Files on first run (data stays out).</summary>
public static class ClientInstall
{
    public const string ExeName = "SecureInstaller.exe";

    public static string DefaultInstallDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SecureInstaller");

    // Exactly what build-portable.ps1 ships beside a server.json: nothing else (vault, logs, DuLieu, plain data files) is copied.
    static readonly string[] TopFiles =
    {
        "D3DCompiler_47_cor3.dll", "PenImc_cor3.dll", "PresentationNative_cor3.dll", "vcruntime140_cor3.dll", "wpfgfx_cor3.dll",
        "HUONG-DAN-SU-DUNG.txt",
    };
    static readonly string[] TreeDirs = { "Script-mau", "tools" };

    static string Full(string p) => Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    public static bool IsInstalledCopy(string exeDir, string installDir) =>
        string.Equals(Full(exeDir), Full(installDir), StringComparison.OrdinalIgnoreCase);

    /// <summary>Strips a "+commit" suffix; null when either side has no digits.</summary>
    public static int? CompareVersions(string a, string b)
    {
        static string Strip(string s) { var i = s.IndexOf('+'); return i < 0 ? s : s[..i]; }
        return Versioning.VersionComparer.Compare(Strip(a), Strip(b));
    }

    internal static string? FileVersion(string exe)
    {
        try { return FileVersionInfo.GetVersionInfo(exe).ProductVersion; } catch { return null; }
    }

    /// <summary>True when the installed exe has the same or a newer version, so nothing is copied.
    /// An unreadable installed version means copy; an unreadable source version never replaces an installed exe that has one.</summary>
    public static bool InstalledIsSameOrNewer(string sourceExe, string installDir, Func<string, string?>? version = null)
    {
        version ??= FileVersion;
        try
        {
            var inst = Path.Combine(installDir, ExeName);
            if (!File.Exists(inst)) return false;
            var theirs = version(inst);
            if (string.IsNullOrWhiteSpace(theirs) || CompareVersions(theirs, theirs) is null) return false;
            var mine = version(sourceExe);
            if (string.IsNullOrWhiteSpace(mine)) return true;
            return CompareVersions(theirs, mine) is not (< 0);   // incomparable: keep the installed one
        }
        catch { return false; }
    }

    /// <summary>Startup decision (server mode only). Returns true when the installed exe should be started instead of this one.
    /// Any failure is reported through log and returns false: the program then runs from the current folder.</summary>
    public static bool InstallIfNeeded(string exeDir, string installDir, string? desktopDir = null, string? startMenuDir = null,
        Action<Exception>? log = null, Func<string, string?>? version = null,
        string? lockName = null, TimeSpan? lockWait = null, IProgress<double>? progress = null)
    {
        try
        {
            if (!(ServerConfig.TryLoad(exeDir)?.IsUsable ?? false) || IsInstalledCopy(exeDir, installDir)) return false;
            // Two starts at once must not delete each other's .new files: one lock, state re-read inside it.
            using (var held = AtomicCopy.AcquireLock(lockName, lockWait))
            {
                if (held is null) throw new TimeoutException("Another SecureInstaller start is still installing the program.");
                if (!InstalledIsSameOrNewer(Path.Combine(exeDir, ExeName), installDir, version)) CopyProgram(exeDir, installDir, progress);
                else SyncServerJson(exeDir, installDir);
            }
            var installedExe = Path.Combine(installDir, ExeName);
            if (!File.Exists(installedExe)) return false;
            CreateShortcuts(installedExe, desktopDir, startMenuDir, log);
            return true;
        }
        catch (Exception ex)
        {
            try { log?.Invoke(ex); } catch { }
            return false;
        }
    }

    /// <summary>The source server.json replaces the installed one when that is missing, unusable or has another signing key
    /// (a new server installed on purpose); the same key keeps the installed file.</summary>
    static bool NeedsServerJson(string fromDir, string toDir)
    {
        if (ServerConfig.TryLoad(fromDir) is not { IsUsable: true } src) return false;
        var cur = ServerConfig.TryLoad(toDir);
        return cur is not { IsUsable: true } || cur.SigningPublicKeyB64 != src.SigningPublicKeyB64;
    }

    static void SyncServerJson(string fromDir, string toDir)
    {
        if (NeedsServerJson(fromDir, toDir))
            AtomicCopy.Replace(new[] { (Path.Combine(fromDir, ServerConfig.FileName), Path.Combine(toDir, ServerConfig.FileName)) });
    }

    /// <summary>Copies the program (allow-list, reparse points skipped). Everything is staged as .new first and moved into
    /// place with the exe last. The folder keeps the inherited Program Files ACL (users read, admins write):
    /// SecureDirectory.CreateProtected would lock ordinary users out of the folder they start the program from.
    /// Throws on failure (the caller falls back).</summary>
    public static void CopyProgram(string fromDir, string toDir, IProgress<double>? progress = null)
    {
        Directory.CreateDirectory(toDir);
        AtomicCopy.DeleteLeftovers(toDir);
        var files = ProgramFiles(fromDir, toDir, NeedsServerJson(fromDir, toDir));
        foreach (var must in RequiredFiles)
            if (!files.Any(x => Path.GetFileName(x.Target) == must && Path.GetDirectoryName(x.Target) == Full(toDir)))
                throw new FileNotFoundException("Incomplete program, not installed: " + must);
        AtomicCopy.Replace(files, progress);
    }

    /// <summary>The exe and the WPF native DLLs: without one of them the program cannot start.</summary>
    internal static IEnumerable<string> RequiredFiles => TopFiles.Where(x => x.EndsWith("_cor3.dll")).Append(ExeName);

    /// <summary>The allow-list: which files of fromDir belong to the program, the exe last. Also what a self-update applies (never server.json).</summary>
    internal static List<(string Source, string Target)> ProgramFiles(string fromDir, string toDir, bool serverJson)
    {
        var files = new List<(string, string)>();
        void Add(string rel)
        {
            var s = Path.Combine(fromDir, rel);
            if (File.Exists(s) && !AtomicCopy.IsReparse(s)) files.Add((s, Path.Combine(toDir, rel)));
        }
        void Tree(string rel)
        {
            var d = Path.Combine(fromDir, rel);
            if (!Directory.Exists(d) || AtomicCopy.IsReparse(d)) return;
            foreach (var f in Directory.GetFiles(d))
                if (!f.EndsWith(".part", StringComparison.OrdinalIgnoreCase)) Add(Path.Combine(rel, Path.GetFileName(f)));
            foreach (var sub in Directory.GetDirectories(d)) Tree(Path.Combine(rel, Path.GetFileName(sub)));
        }
        foreach (var t in TreeDirs) Tree(t);
        foreach (var f in TopFiles) Add(f);
        foreach (var x in Directory.GetFiles(fromDir, "mau-*.xlsx")) Add(Path.GetFileName(x));
        if (serverJson) Add(ServerConfig.FileName);
        Add(ExeName);   // last: an exe in place means a complete install
        return files;
    }

    /// <summary>"SecureInstaller" on the all-users Desktop and Start Menu (folders can be passed in). Never throws.</summary>
    public static void CreateShortcuts(string exePath, string? desktopDir = null, string? startMenuDir = null, Action<Exception>? log = null)
    {
        try
        {
            desktopDir ??= Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
            startMenuDir ??= Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
            dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            foreach (var dir in new[] { desktopDir, startMenuDir })
            {
                try
                {
                    dynamic lnk = sh.CreateShortcut(Path.Combine(dir, "SecureInstaller.lnk"));
                    lnk.TargetPath = exePath;
                    lnk.WorkingDirectory = Path.GetDirectoryName(exePath);
                    lnk.Save();
                }
                catch (Exception ex) { try { log?.Invoke(ex); } catch { } }
            }
        }
        catch (Exception ex) { try { log?.Invoke(ex); } catch { } }
    }
}
