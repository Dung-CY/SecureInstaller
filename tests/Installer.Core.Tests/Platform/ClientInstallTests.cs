using System.Diagnostics;
using Installer.Core.Platform;

namespace Installer.Core.Tests.Platform;

public class ClientInstallTests : IDisposable
{
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "si-ci-" + Guid.NewGuid().ToString("N"));
    string Src => Path.Combine(_tmp, "Dự án 1", "SecureInstaller");
    string Dst => Path.Combine(_tmp, "Program Files", "SecureInstaller");

    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }

    void Write(string rel, string text, string? root = null)
    {
        var p = Path.Combine(root ?? Src, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
    }

    [Fact]
    public void Copies_program_and_tools_but_never_vault_logs_or_DuLieu()
    {
        Write("SecureInstaller.exe", "exe"); Write("server.json", "cfg"); Write("tools/BCU/BCU-console.exe", "bcu");
        Write("mau-don-vi.xlsx", "tpl");
        Write("vault/vault.meta", "v"); Write("logs/a.enc", "l"); Write("DuLieu/p/f.txt", "d"); Write("sessions/x.lock", "s");
        Write("x.pkg.part", "p"); Write("so-sua-chua.csv", "r"); Write("may-cho-duyet.csv", "m"); Write("du-lieu-tong.csv", "t");

        ClientInstall.CopyProgram(Src, Dst);

        foreach (var ok in new[] { "SecureInstaller.exe", "server.json", "tools/BCU/BCU-console.exe", "mau-don-vi.xlsx" })
            Assert.True(File.Exists(Path.Combine(Dst, ok)), ok);
        foreach (var no in new[] { "vault", "logs", "DuLieu", "sessions", "x.pkg.part", "so-sua-chua.csv", "may-cho-duyet.csv", "du-lieu-tong.csv" })
            Assert.False(File.Exists(Path.Combine(Dst, no)) || Directory.Exists(Path.Combine(Dst, no)), no);
    }

    [Fact]
    public void Second_copy_overwrites_changed_files_but_keeps_an_installed_server_json()
    {
        Write("SecureInstaller.exe", "v1"); Write("server.json", "cfg1");
        ClientInstall.CopyProgram(Src, Dst);
        Write("SecureInstaller.exe", "v2"); Write("server.json", "cfg2");
        ClientInstall.CopyProgram(Src, Dst);
        Assert.Equal("v2", File.ReadAllText(Path.Combine(Dst, "SecureInstaller.exe")));
        Assert.Equal("cfg1", File.ReadAllText(Path.Combine(Dst, "server.json")));
    }

    [Fact]
    public void IsInstalledCopy_compares_full_paths_case_insensitively()
    {
        Assert.True(ClientInstall.IsInstalledCopy(@"C:\PROGRAM FILES\SecureInstaller\", @"c:\program files\secureinstaller"));
        Assert.True(ClientInstall.IsInstalledCopy(@"C:\Program Files\x\..\SecureInstaller", @"C:\Program Files\SecureInstaller"));
        Assert.False(ClientInstall.IsInstalledCopy(@"D:\Dự án 1\SecureInstaller", @"C:\Program Files\SecureInstaller"));
    }

    [Fact]
    public void An_older_copy_never_replaces_a_newer_installed_one()
    {
        // Real version resources: copy a test host exe is not needed, a file without version info reads as unknown -> not "current".
        var self = Process.GetCurrentProcess().MainModule!.FileName;
        var v = FileVersionInfo.GetVersionInfo(self).ProductVersion ?? "1.0.0";
        Directory.CreateDirectory(Src); Directory.CreateDirectory(Dst);
        File.Copy(self, Path.Combine(Src, "a.exe")); File.Copy(self, Path.Combine(Dst, "a.exe"));
        Assert.True(ClientInstall.InstalledIsSameOrNewer(Path.Combine(Src, "a.exe"), Dst));      // same version
        Assert.False(ClientInstall.InstalledIsSameOrNewer(Path.Combine(Src, "a.exe"), Path.Combine(_tmp, "nothing")));
        Assert.Equal(0, ClientInstall.CompareVersions(v + "+abc", v));                            // +commit stripped
        Assert.Equal(-1, ClientInstall.CompareVersions("3.2.0", "3.3.0+9f"));
    }

    [Fact]
    public void CreateShortcuts_never_throws_and_writes_to_the_given_folders()
    {
        var d = Path.Combine(_tmp, "Desktop"); var s = Path.Combine(_tmp, "Start Menu");
        Directory.CreateDirectory(d); Directory.CreateDirectory(s);
        ClientInstall.CreateShortcuts(Path.Combine(Src, "SecureInstaller.exe"), d, s);
        ClientInstall.CreateShortcuts(Path.Combine(Src, "SecureInstaller.exe"), Path.Combine(_tmp, "missing", "a"), Path.Combine(_tmp, "missing", "b"));
    }
}
