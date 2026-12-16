using System.Text.Json;
using Installer.Core.Model;
using Installer.Core.Platform;
using Installer.Core.Server;

namespace Installer.Core.Tests.Platform;

public class ClientInstallTests : IDisposable
{
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "si-ci-" + Guid.NewGuid().ToString("N"));
    string Src => Path.Combine(_tmp, "Dự án 1", "SecureInstaller");
    string Dst => Path.Combine(_tmp, "Program Files", "SecureInstaller");
    string Desk => Path.Combine(_tmp, "Desktop");
    string Start => Path.Combine(_tmp, "Start Menu");

    public ClientInstallTests() { Directory.CreateDirectory(Desk); Directory.CreateDirectory(Start); }
    public void Dispose()
    {
        try { foreach (var f in Directory.GetFiles(_tmp, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); } catch { }
        try { Directory.Delete(_tmp, true); } catch { }
    }

    void Write(string rel, string text, string? root = null)
    {
        var p = Path.Combine(root ?? Src, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
        if (rel == "SecureInstaller.exe")   // a complete program needs the five WPF native DLLs too
            foreach (var d in new[] { "D3DCompiler_47_cor3.dll", "PenImc_cor3.dll", "PresentationNative_cor3.dll", "vcruntime140_cor3.dll", "wpfgfx_cor3.dll" })
            {
                var dp = Path.Combine(Path.GetDirectoryName(p)!, d);
                if (!File.Exists(dp)) File.WriteAllText(dp, "dll");
            }
    }

    void Config(string root, string key = "K1", bool complete = true) =>
        Write("server.json", JsonSerializer.Serialize(new ServerConfig(complete ? new() { "10.0.0.1" } : new(), 8443, "pin", Guid.NewGuid(), key), Json.Options), root);

    // Fake version reader: the exe's text is its version.
    static string? Ver(string exe) { var t = File.ReadAllText(exe); return t.Length == 0 ? null : t; }


    [Fact]
    public void Copies_program_and_tools_but_never_vault_logs_or_DuLieu()
    {
        Write("SecureInstaller.exe", "1.0"); Config(Src); Write("tools/BCU/BCU-console.exe", "bcu"); Write("Script-mau/a.ps1", "s");
        Write("mau-don-vi.xlsx", "tpl"); Write("wpfgfx_cor3.dll", "d"); Write("HUONG-DAN-SU-DUNG.txt", "g");
        Write("vault/vault.meta", "v"); Write("logs/a.enc", "l"); Write("DuLieu/p/f.txt", "d"); Write("sessions/x.lock", "s");
        Write("x.pkg.part", "p"); Write("so-sua-chua.csv", "r"); Write("may-cho-duyet.csv", "m"); Write("du-lieu-tong.csv", "t"); Write("random.dll", "r");

        ClientInstall.CopyProgram(Src, Dst);

        foreach (var ok in new[] { "SecureInstaller.exe", "server.json", "tools/BCU/BCU-console.exe", "wpfgfx_cor3.dll", "HUONG-DAN-SU-DUNG.txt" })
            Assert.True(File.Exists(Path.Combine(Dst, ok)), ok);
        foreach (var no in new[] { "vault", "logs", "DuLieu", "sessions", "x.pkg.part", "so-sua-chua.csv", "may-cho-duyet.csv", "du-lieu-tong.csv", "random.dll", "Script-mau", "mau-don-vi.xlsx" })
            Assert.False(File.Exists(Path.Combine(Dst, no)) || Directory.Exists(Path.Combine(Dst, no)), no);
        Assert.Empty(Directory.GetFiles(Dst, "*.new", SearchOption.AllDirectories));
    }

    [Fact]
    public void Copies_the_notifier_beside_the_exe()
    {
        Write("SecureInstaller.exe", "1.0"); Config(Src); Write("SecureInstaller.ThongBao.exe", "tb"); Write("SecureInstaller.ThongBao.exe.config", "cfg");
        ClientInstall.CopyProgram(Src, Dst);
        Assert.Equal("tb", File.ReadAllText(Path.Combine(Dst, "SecureInstaller.ThongBao.exe")));
        Assert.True(File.Exists(Path.Combine(Dst, "SecureInstaller.ThongBao.exe.config")));
        Assert.Contains(ClientInstall.ProgramFiles(Src, Dst, false), f => Path.GetFileName(f.Source) == "SecureInstaller.ThongBao.exe");   // what a self-update applies
    }

    [Fact]
    public void Second_copy_overwrites_changed_files_even_read_only_ones()
    {
        Write("SecureInstaller.exe", "v1"); Write("wpfgfx_cor3.dll", "a"); Config(Src);
        ClientInstall.CopyProgram(Src, Dst);
        File.SetAttributes(Path.Combine(Dst, "SecureInstaller.exe"), FileAttributes.ReadOnly);
        File.SetAttributes(Path.Combine(Src, "wpfgfx_cor3.dll"), FileAttributes.ReadOnly);
        Write("SecureInstaller.exe", "v2");
        File.SetAttributes(Path.Combine(Src, "wpfgfx_cor3.dll"), FileAttributes.Normal); Write("wpfgfx_cor3.dll", "b");
        File.SetAttributes(Path.Combine(Src, "wpfgfx_cor3.dll"), FileAttributes.ReadOnly);
        ClientInstall.CopyProgram(Src, Dst);
        Assert.Equal("v2", File.ReadAllText(Path.Combine(Dst, "SecureInstaller.exe")));
        Assert.Equal("b", File.ReadAllText(Path.Combine(Dst, "wpfgfx_cor3.dll")));
        Assert.False(File.GetAttributes(Path.Combine(Dst, "SecureInstaller.exe")).HasFlag(FileAttributes.ReadOnly));
        File.SetAttributes(Path.Combine(Src, "wpfgfx_cor3.dll"), FileAttributes.Normal);
    }

    [Fact]
    public void A_failing_file_leaves_the_old_exe_in_place_and_no_new_leftovers()
    {
        Write("SecureInstaller.exe", "v1", Dst); Write("wpfgfx_cor3.dll", "old", Dst);
        Write("SecureInstaller.exe", "v2"); Write("wpfgfx_cor3.dll", "new"); Config(Src);
        using (new FileStream(Path.Combine(Dst, "wpfgfx_cor3.dll"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<Exception>(() => ClientInstall.CopyProgram(Src, Dst));
        Assert.Equal("v1", File.ReadAllText(Path.Combine(Dst, "SecureInstaller.exe")));
        Assert.Empty(Directory.GetFiles(Dst, "*.new", SearchOption.AllDirectories));
    }

    [Fact]
    public void A_fresh_failed_copy_leaves_no_exe()
    {
        Write("SecureInstaller.exe", "v2"); Write("wpfgfx_cor3.dll", "new"); Config(Src);
        Write("wpfgfx_cor3.dll", "old", Dst);
        using (new FileStream(Path.Combine(Dst, "wpfgfx_cor3.dll"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<Exception>(() => ClientInstall.CopyProgram(Src, Dst));
        Assert.False(File.Exists(Path.Combine(Dst, "SecureInstaller.exe")));
    }

    [Fact]
    public void Leftover_new_files_are_deleted_at_the_start_of_a_copy()
    {
        Write("SecureInstaller.exe", "v1"); Config(Src);
        Write("tools/x.exe.new", "junk", Dst);
        ClientInstall.CopyProgram(Src, Dst);
        Assert.False(File.Exists(Path.Combine(Dst, "tools", "x.exe.new")));
    }

    [Fact]
    public void IsInstalledCopy_compares_full_paths_case_insensitively()
    {
        Assert.True(ClientInstall.IsInstalledCopy(@"C:\PROGRAM FILES\SecureInstaller\", @"c:\program files\secureinstaller"));
        Assert.True(ClientInstall.IsInstalledCopy(@"C:\Program Files\x\..\SecureInstaller", @"C:\Program Files\SecureInstaller"));
        Assert.False(ClientInstall.IsInstalledCopy(@"D:\Dự án 1\SecureInstaller", @"C:\Program Files\SecureInstaller"));
    }

    [Fact]
    public void Versions_strip_the_commit_suffix()
    {
        Assert.Equal(0, ClientInstall.CompareVersions("3.3.0+abc", "3.3.0"));
        Assert.Equal(-1, ClientInstall.CompareVersions("3.2.0", "3.3.0+9f"));
    }

    [Fact]
    public void An_older_copy_never_replaces_a_newer_installed_one()
    {
        Write("SecureInstaller.exe", "3.2.0"); Config(Src);
        Write("SecureInstaller.exe", "3.3.0+ab", Dst); Write("wpfgfx_cor3.dll", "keep", Dst); Write("wpfgfx_cor3.dll", "src");
        Assert.True(ClientInstall.InstallIfNeeded(Src, Dst, Desk, Start, version: Ver));
        Assert.Equal("3.3.0+ab", File.ReadAllText(Path.Combine(Dst, "SecureInstaller.exe")));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(Dst, "wpfgfx_cor3.dll")));
    }

    [Fact]
    public void A_newer_copy_installs_and_the_installed_copy_starts()
    {
        Write("SecureInstaller.exe", "3.3.0"); Config(Src); Write("SecureInstaller.exe", "3.2.0", Dst);
        Assert.True(ClientInstall.InstallIfNeeded(Src, Dst, Desk, Start, version: Ver));
        Assert.Equal("3.3.0", File.ReadAllText(Path.Combine(Dst, "SecureInstaller.exe")));
    }

    [Fact]
    public void An_unreadable_installed_version_is_replaced_but_an_unreadable_source_version_is_not()
    {
        Write("SecureInstaller.exe", "3.3.0"); Config(Src); Write("SecureInstaller.exe", "", Dst);
        Assert.True(ClientInstall.InstallIfNeeded(Src, Dst, Desk, Start, version: Ver));
        Assert.Equal("3.3.0", File.ReadAllText(Path.Combine(Dst, "SecureInstaller.exe")));
        Write("SecureInstaller.exe", "");
        Assert.True(ClientInstall.InstalledIsSameOrNewer(Path.Combine(Src, "SecureInstaller.exe"), Dst, Ver));
    }

    [Fact]
    public void Folder_mode_and_a_broken_server_json_do_nothing()
    {
        Write("SecureInstaller.exe", "3.3.0");
        Assert.False(ClientInstall.InstallIfNeeded(Src, Dst, Desk, Start, version: Ver));      // no server.json
        Config(Src, complete: false);
        Assert.False(ClientInstall.InstallIfNeeded(Src, Dst, Desk, Start, version: Ver));      // incomplete
        Write("server.json", "{not json");
        Assert.False(ClientInstall.InstallIfNeeded(Src, Dst, Desk, Start, version: Ver));
        Assert.False(Directory.Exists(Dst));
        Assert.Empty(Directory.GetFiles(Desk));
    }

    [Fact]
    public void The_installed_copy_just_continues()
    {
        Write("SecureInstaller.exe", "3.3.0", Dst); Config(Dst);
        Assert.False(ClientInstall.InstallIfNeeded(Dst, Dst, Desk, Start, version: Ver));
        Assert.Empty(Directory.GetFiles(Desk));
    }

    [Fact]
    public void A_failed_install_is_logged_and_falls_back()
    {
        Write("SecureInstaller.exe", "3.3.0"); Config(Src);
        Write("blocker", "file", _tmp);
        var logged = new List<Exception>();
        // the install "folder" is a file: CopyProgram cannot create it
        Assert.False(ClientInstall.InstallIfNeeded(Src, Path.Combine(_tmp, "blocker"), Desk, Start, logged.Add, Ver));
        Assert.Single(logged);
    }

    [Fact]
    public void server_json_is_kept_for_the_same_key_and_replaced_for_another_key_or_when_unusable()
    {
        Write("SecureInstaller.exe", "3.3.0"); Write("SecureInstaller.exe", "3.3.0", Dst);
        Config(Src, "K1"); Config(Dst, "K1");
        var mine = File.ReadAllText(Path.Combine(Dst, "server.json"));
        Write("server.json", File.ReadAllText(Path.Combine(Dst, "server.json")).Replace("10.0.0.1", "10.0.0.9"), Src);   // same key, other address
        ClientInstall.InstallIfNeeded(Src, Dst, Desk, Start, version: Ver);              // same version: nothing else is copied
        Assert.Equal(mine, File.ReadAllText(Path.Combine(Dst, "server.json")));

        Config(Src, "K2");                                                               // a new server
        ClientInstall.InstallIfNeeded(Src, Dst, Desk, Start, version: Ver);
        Assert.Equal("K2", ServerConfig.TryLoad(Dst)!.SigningPublicKeyB64);

        Write("server.json", "garbage", Dst);                                            // unusable installed file
        ClientInstall.InstallIfNeeded(Src, Dst, Desk, Start, version: Ver);
        Assert.Equal("K2", ServerConfig.TryLoad(Dst)!.SigningPublicKeyB64);
    }

    [Fact]
    public void CreateShortcuts_writes_both_links_with_the_right_target_and_logs_a_failing_folder()
    {
        var exe = Path.Combine(Dst, "SecureInstaller.exe");
        var logged = new List<Exception>();
        ClientInstall.CreateShortcuts(exe, Desk, Path.Combine(_tmp, "missing", "b"), logged.Add);
        Assert.Single(logged);
        ClientInstall.CreateShortcuts(exe, Desk, Start);
        foreach (var d in new[] { Desk, Start })
        {
            var lnk = Path.Combine(d, "SecureInstaller.lnk");
            Assert.True(File.Exists(lnk));
            dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            Assert.Equal(exe, (string)sh.CreateShortcut(lnk).TargetPath);
        }
    }

    [Fact]
    public void Shortcuts_are_created_even_when_nothing_is_copied()
    {
        Write("SecureInstaller.exe", "3.3.0"); Config(Src); Write("SecureInstaller.exe", "3.3.0", Dst); Config(Dst);
        Assert.True(ClientInstall.InstallIfNeeded(Src, Dst, Desk, Start, version: Ver));
        Assert.True(File.Exists(Path.Combine(Desk, "SecureInstaller.lnk")));
        Assert.True(File.Exists(Path.Combine(Start, "SecureInstaller.lnk")));
    }

    [Fact]
    public void Two_starts_at_once_both_hand_over_with_a_complete_install()
    {
        Write("SecureInstaller.exe", "3.3.0"); Config(Src);
        File.WriteAllBytes(Path.Combine(Src, "wpfgfx_cor3.dll"), new byte[8_000_000]);
        using var gate = new Barrier(2); var lockName = "SI.Test." + Guid.NewGuid().ToString("N");
        var results = new bool[2];
        var threads = Enumerable.Range(0, 2).Select(i => new Thread(() =>
        {
            gate.SignalAndWait();
            results[i] = ClientInstall.InstallIfNeeded(Src, Dst, Desk, Start, version: Ver, lockName: lockName);
        })).ToList();
        threads.ForEach(x => x.Start()); threads.ForEach(x => x.Join());
        Assert.All(results, Assert.True);
        Assert.Equal("3.3.0", File.ReadAllText(Path.Combine(Dst, "SecureInstaller.exe")));
        Assert.Equal(8_000_000, new FileInfo(Path.Combine(Dst, "wpfgfx_cor3.dll")).Length);
        Assert.Empty(Directory.GetFiles(Dst, "*.new", SearchOption.AllDirectories));
    }

    [Fact]
    public void A_failed_write_removes_its_own_partial_new_file()
    {
        Write("a.txt", "x");
        var tmp = Path.Combine(_tmp, "t", "a.txt") + AtomicCopy.Suffix;
        Directory.CreateDirectory(Path.GetDirectoryName(tmp)!);
        Assert.ThrowsAny<Exception>(() => AtomicCopy.Replace(new[] { (Path.Combine(Src, "a.txt"), Path.Combine(_tmp, "t", "a.txt")), (Path.Combine(Src, "missing"), Path.Combine(_tmp, "t", "b.txt")) }));
        Assert.Empty(Directory.GetFiles(Path.Combine(_tmp, "t")));
    }

    [Fact]
    public void An_incomplete_program_is_never_installed()
    {
        Write("SecureInstaller.exe", "3.3.0"); Config(Src);
        File.Delete(Path.Combine(Src, "PenImc_cor3.dll"));
        Assert.ThrowsAny<Exception>(() => ClientInstall.CopyProgram(Src, Dst));
        Assert.False(File.Exists(Path.Combine(Dst, "SecureInstaller.exe")));
    }

    [Fact]
    public void A_lock_abandoned_by_a_dead_thread_can_be_taken_again()
    {
        var name = "SI.Test." + Guid.NewGuid().ToString("N");
        var t = new Thread(() => AtomicCopy.AcquireLock(name));   // ends without releasing
        t.Start(); t.Join();
        using var held = AtomicCopy.AcquireLock(name, TimeSpan.FromSeconds(5));
        Assert.NotNull(held);
    }
}
