using System.Diagnostics;

namespace Installer.Core.Platform;

/// <summary>Server mode: the program copies itself to Program Files on first run (data stays out).</summary>
public static class ClientInstall
{
    public static string DefaultInstallDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SecureInstaller");

    static readonly string[] SkipDirs = { "vault", "logs", "DuLieu", "sessions" };
    // Plain data the app writes next to the exe (so-sua-chua.csv, may-cho-duyet.csv, *.enc, *.sig...): program, not data.
    static readonly string[] SkipExt = { ".part", ".csv", ".enc", ".sig", ".da-chuyen" };

    static string Full(string p) => Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    public static bool IsInstalledCopy(string exeDir, string installDir) =>
        string.Equals(Full(exeDir), Full(installDir), StringComparison.OrdinalIgnoreCase);

    /// <summary>Strips a "+commit" suffix; null when either side has no digits.</summary>
    public static int? CompareVersions(string a, string b)
    {
        static string Strip(string s) { var i = s.IndexOf('+'); return i < 0 ? s : s[..i]; }
        return Versioning.VersionComparer.Compare(Strip(a), Strip(b));
    }

    /// <summary>True when an exe of the same name in installDir has the same or a newer version: then nothing is copied.</summary>
    public static bool InstalledIsSameOrNewer(string exePath, string installDir)
    {
        try
        {
            var inst = Path.Combine(installDir, Path.GetFileName(exePath));
            if (!File.Exists(inst)) return false;
            var mine = FileVersionInfo.GetVersionInfo(exePath).ProductVersion;
            var theirs = FileVersionInfo.GetVersionInfo(inst).ProductVersion;
            return mine != null && theirs != null && CompareVersions(theirs, mine) is >= 0;
        }
        catch { return false; }
    }

    /// <summary>Copies the program; an existing server.json in the target is kept. Throws on failure (caller falls back).
    /// The folder gets the inherited Program Files ACL (users read, admins write), not SecureDirectory.CreateProtected,
    /// which would lock ordinary users out of the folder they start the program from.</summary>
    public static void CopyProgram(string fromDir, string toDir)
    {
        Directory.CreateDirectory(toDir);
        Copy(fromDir, toDir, top: true);
    }

    static void Copy(string from, string to, bool top)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from))
        {
            var name = Path.GetFileName(f);
            if (SkipExt.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase)) continue;
            var dest = Path.Combine(to, name);
            if (top && name.Equals("server.json", StringComparison.OrdinalIgnoreCase) && File.Exists(dest)) continue;
            File.Copy(f, dest, true);
        }
        foreach (var d in Directory.GetDirectories(from))
        {
            var name = Path.GetFileName(d);
            if (top && SkipDirs.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            Copy(d, Path.Combine(to, name), false);
        }
    }

    /// <summary>"SecureInstaller" on the all-users Desktop and Start Menu (folders can be passed in). Never throws.</summary>
    public static void CreateShortcuts(string exePath, string? desktopDir = null, string? startMenuDir = null, Action<Exception>? log = null)
    {
        desktopDir ??= Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
        startMenuDir ??= Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
        foreach (var dir in new[] { desktopDir, startMenuDir })
        {
            try
            {
                var shell = Type.GetTypeFromProgID("WScript.Shell")!;
                dynamic sh = Activator.CreateInstance(shell)!;
                dynamic lnk = sh.CreateShortcut(Path.Combine(dir, "SecureInstaller.lnk"));
                lnk.TargetPath = exePath;
                lnk.WorkingDirectory = Path.GetDirectoryName(exePath);
                lnk.Save();
            }
            catch (Exception ex) { try { log?.Invoke(ex); } catch { } }
        }
    }
}
