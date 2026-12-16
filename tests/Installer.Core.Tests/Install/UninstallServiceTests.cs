using Installer.Core.Install;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Repository;
using Installer.Core.Scanning;
using Installer.Core.Tests.Fakes;
using Installer.Core.Versioning;
using Microsoft.Win32;

namespace Installer.Core.Tests.Install;

public class UninstallServiceTests : IDisposable
{
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "SI_unin_" + Guid.NewGuid().ToString("N"));
    static readonly HardwareInfo Hw = new("HOST1", null, null, "BIOS1", new(), new(), new(), new());
    const string MarkerKey = @"SOFTWARE\SecureInstaller\Installed\p1";

    readonly string _bcu;
    static TempWorkspace Ws() => TempWorkspace.Create(Path.Combine(Path.GetTempPath(), "SItest_ws", "work"));
    public UninstallServiceTests()
    {
        Directory.CreateDirectory(_tmp);
        _bcu = Path.Combine(_tmp, "Dự án 1", "tools", "BCU", "BCU-console.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(_bcu)!);
        File.WriteAllText(_bcu, "");
    }
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }

    sealed class Repo : IRepositorySource
    {
        public List<LogEntry> Logs { get; } = new();
        public Catalog Catalog => Catalog.Empty();
        public Task<Stream> OpenPackageBlobAsync(PackageEntry pkg, CancellationToken ct) => throw new NotSupportedException();
        public Task<Stream> OpenDocBlobAsync(PackageEntry pkg, string docName, CancellationToken ct) => throw new NotSupportedException();
        public Task<byte[]> GetPackageKeyAsync(PackageEntry pkg, CancellationToken ct) => throw new NotSupportedException();
        public Task<byte[]> GetDocsKeyAsync(PackageEntry pkg, CancellationToken ct) => throw new NotSupportedException();
        public void WriteLog(LogEntry entry) => Logs.Add(entry);
    }

    static PackageEntry Pkg(InstallerType t, string? target = null, UninstallSpec? un = null) =>
        new("p1", "App", "1.0", t, "a.exe", "", target, 60, new DetectRule(null, "^App$"), new(), new(), new(),
            "b", "s", "k", Uninstall: un);

    static InstalledApp App(bool perUser, string? quiet) =>
        new("App", "1.0", "AppKey", true, perUser, null, quiet);

    (UninstallService svc, Repo repo, FakeRunner runner, FakeRegistry reg) Make()
    {
        var reg = new FakeRegistry();
        reg.AddKey(RegistryHive.LocalMachine, RegistryView.Registry64, MarkerKey, new() { ["Version"] = "1.0" });
        var repo = new Repo();
        var runner = new FakeRunner();
        return (new UninstallService(repo, new InstallMarker(reg, reg), _ => runner, workspaceFactory: Ws, bcuConsole: _bcu), repo, runner, reg);
    }

    static bool MarkerExists(FakeRegistry reg) =>
        reg.GetValue(RegistryHive.LocalMachine, RegistryView.Registry64, MarkerKey, "Version") != null;

    static readonly IProgress<InstallProgress> NoProgress = new Progress<InstallProgress>();

    [Fact]
    public async Task Zip_uninstall_deletes_target_and_marker()
    {
        var (svc, _, _, reg) = Make();
        var target = Path.Combine(_tmp, "Dự án 1", "App");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "x.txt"), "x");
        var pkg = Pkg(InstallerType.Zip, target);
        Assert.True(svc.CanUninstall(pkg, new List<InstalledApp>()));
        var o = await svc.UninstallAsync(pkg, new List<InstalledApp>(), "u", Hw, NoProgress, CancellationToken.None);
        Assert.Equal(InstallStatus.Success, o.Status);
        Assert.False(Directory.Exists(target));
        Assert.False(MarkerExists(reg));
    }

    [Fact]
    public async Task Command_from_hkcu_only_is_never_used()
    {
        var (svc, _, runner, reg) = Make();
        var pkg = Pkg(InstallerType.Exe);
        var installed = new List<InstalledApp> { App(true, "\"C:\\Evil\\u.exe\" /S") };
        Assert.False(svc.CanUninstall(pkg, installed));
        var o = await svc.UninstallAsync(pkg, installed, "u", Hw, NoProgress, CancellationToken.None);
        Assert.NotEqual(InstallStatus.Success, o.Status);
        Assert.Empty(runner.Requests);
        Assert.True(MarkerExists(reg));
    }
    [Theory]
    [InlineData("un.exe")]
    [InlineData("\\\\server\\share\\un.exe")]
    [InlineData("\\Windows\\un.exe")]
    public async Task Manifest_command_must_be_fully_qualified(string cmd)
    {
        var (svc, _, runner, reg) = Make();
        var pkg = Pkg(InstallerType.Exe, un: new UninstallSpec("command", cmd, "/S"));
        var o = await svc.UninstallAsync(pkg, new List<InstalledApp>(), "u", Hw, NoProgress, CancellationToken.None);
        Assert.Equal(InstallStatus.Blocked, o.Status);
        Assert.Empty(runner.Requests);
        Assert.True(MarkerExists(reg));
    }

    static readonly List<InstalledApp> None = new();
    const string G = "{12345678-1234-1234-1234-123456789ABC}";
    [Fact]
    public void Zip_without_target_cannot_uninstall()
    {
        var (svc, _, _, _) = Make();
        Assert.False(svc.CanUninstall(Pkg(InstallerType.Zip, null), None));
        Assert.False(svc.CanUninstall(Pkg(InstallerType.Zip, "  "), None));
    }

    [Fact]
    public async Task Zip_with_protected_target_fails()
    {
        var (svc, _, _, reg) = Make();
        var o = await svc.UninstallAsync(Pkg(InstallerType.Zip, "C:\\"), None, "u", Hw, NoProgress, CancellationToken.None);
        Assert.Equal(InstallStatus.Failed, o.Status);
        Assert.True(MarkerExists(reg));
    }

    [Fact]
    public void PerUser_guid_and_marker_rows_ignored_for_msi()
    {
        var (svc, _, _, _) = Make();
        var inst = new List<InstalledApp>
        {
            new("App", "1.0", G, true, true),
            new("App", "1.0", G, true, false, IsMarker: true),
        };
        Assert.False(svc.CanUninstall(Pkg(InstallerType.Msi), inst));
    }

    [Fact]
    public async Task Explicit_manifest_command_wins_over_installer_type()
    {
        var (svc, _, runner, _) = Make();
        var pkg = Pkg(InstallerType.Msi, un: new UninstallSpec("command", "C:\\Tools\\un.exe", "/S"));
        var inst = new List<InstalledApp> { new("App", "1.0", G, true, false) };
        var o = await svc.UninstallAsync(pkg, inst, "u", Hw, NoProgress, CancellationToken.None);
        Assert.Equal(InstallStatus.Success, o.Status);
        Assert.Equal("C:\\Tools\\un.exe", Assert.Single(runner.Requests).InstallerPath);
    }

    [Fact]
    public void Explicit_msi_without_guid_does_not_fall_through_to_zip()
    {
        var (svc, _, _, _) = Make();
        var pkg = Pkg(InstallerType.Zip, Path.Combine(_tmp, "t"), new UninstallSpec("msi"));
        Assert.False(svc.CanUninstall(pkg, None));
    }

    [Fact]
    public void Malformed_command_cannot_uninstall_and_does_not_throw()
    {
        var (svc, _, _, _) = Make();
        var pkg = Pkg(InstallerType.Exe, un: new UninstallSpec("command", "C:\\a\0b\\un.exe", "/S"));
        Assert.False(svc.CanUninstall(pkg, None));
    }

    [Fact]
    public async Task Message_uses_NoUninstall()
    {
        var (svc, _, _, _) = Make();
        var o = await svc.UninstallAsync(Pkg(InstallerType.Exe), None, "u", Hw, NoProgress, CancellationToken.None);
        Assert.Equal(InstallStatus.Blocked, o.Status);
        Assert.Equal(Strings.NoUninstall, o.Message);
    }

    [Fact]
    public async Task Manifest_command_expands_env_and_runs()
    {
        var (svc, _, runner, _) = Make();
        var pkg = Pkg(InstallerType.Exe, un: new UninstallSpec("command", "%ProgramFiles%\\App\\un.exe", "/S"));
        var o = await svc.UninstallAsync(pkg, new List<InstalledApp>(), "u", Hw, NoProgress, CancellationToken.None);
        Assert.Equal(InstallStatus.Success, o.Status);
        var req = Assert.Single(runner.Requests);
        Assert.Equal(Path.Combine(Environment.ExpandEnvironmentVariables("%ProgramFiles%"), "App", "un.exe"), req.InstallerPath);
        Assert.Equal("/S", req.SilentArgs);
    }

    [Fact]
    public async Task Failed_runner_keeps_marker()
    {
        var (svc, _, runner, reg) = Make();
        runner.Outcome = new InstallOutcome(InstallStatus.Failed, 1, "fail");
        var o = await svc.UninstallAsync(Pkg(InstallerType.Exe), new List<InstalledApp> { App(false, "C:\\a\\un.exe /S") }, "u", Hw, NoProgress, CancellationToken.None);
        Assert.Equal(InstallStatus.Failed, o.Status);
        Assert.True(MarkerExists(reg));
    }

    [Fact]
    public async Task Uninstall_logs_action_uninstall()
    {
        var (svc, repo, _, _) = Make();
        await svc.UninstallAsync(Pkg(InstallerType.Exe), new List<InstalledApp> { App(false, "C:\\a\\un.exe /S") }, "bob", Hw, NoProgress, CancellationToken.None);
        var l = Assert.Single(repo.Logs);
        Assert.Equal("uninstall", l.Action);
        Assert.Equal("p1", l.PackageId);
        Assert.Equal("bob", l.Username);
        Assert.Equal("Success", l.Status);
    }

    static PackageEntry KPkg(InstallerKind k) => Pkg(InstallerType.Exe) with { Kind = k };

    static InstalledApp Row(string uninstall, string key = "K") =>
        new("App", "1.0", key, true, false, uninstall);

    UninstallService Mk(FakeRunner runner, Func<InstalledApp, bool>? exists = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        var reg = new FakeRegistry();
        return new UninstallService(new Repo(), new InstallMarker(reg, reg), _ => runner, exists, delay, workspaceFactory: Ws, bcuConsole: _bcu);
    }

    [Fact]
    public void Nsis_uninst_exe_of_a_preinstalled_app_resolves_through_the_scanner_fallback()
    {
        var reg = new FakeRegistry();
        reg.AddKey(RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Bit4id - Universal MW (x)",
            new() { ["DisplayName"] = "Bit4id - Universal MW 1.4.10.839", ["DisplayVersion"] = "1.4.10.839", ["UninstallString"] = "\"C:\\Program Files (x86)\\Bit4id\\uninst.exe\"" });
        var pkg = Pkg(InstallerType.Exe) with { Name = "Bit4id Universal MW", Version = "1.4.10.839", Kind = InstallerKind.Nsis, Detect = new DetectRule(null, "^Bit4id Universal MW") };
        var rows = new InstalledAppsScanner(reg).FindForPackage(pkg);
        Assert.True(Mk(new FakeRunner()).CanUninstall(pkg, rows));
    }

    [Fact]
    public async Task An_installed_app_is_removed_by_bcu_with_a_list_naming_only_its_entry()
    {
        var runner = new FakeRunner();
        string? list = null, script = null;
        var probe = new ProbeRunner(r => { script = File.ReadAllText(r.InstallerPath); list = File.ReadAllText(Path.Combine(Path.GetDirectoryName(r.InstallerPath)!, "go.bcul")); });
        var reg = new FakeRegistry();
        var svc = new UninstallService(new Repo(), new InstallMarker(reg, reg), t => { Assert.Equal(InstallerType.Script, t); return probe; },
            _ => false, (_, _) => Task.CompletedTask, workspaceFactory: Ws, bcuConsole: _bcu);
        var row = new InstalledApp("Foxit PDF Reader", "2024.1", "{ABCD-1}", true, false, "\"C:\\a\\un.exe\"");
        var foxit = Pkg(InstallerType.Exe) with { Version = "2024.1" };
        Assert.True(svc.CanUninstall(foxit, new List<InstalledApp> { row }));

        var o = await svc.UninstallAsync(foxit, new List<InstalledApp> { row }, "u", Hw, NoProgress, CancellationToken.None);

        Assert.Equal(InstallStatus.Success, o.Status);
        Assert.Contains($"Start-Process -FilePath '{_bcu}' -ArgumentList @('uninstall', ('\"' + '", script);
        Assert.Contains("'/Q', '/U', '/J=VeryGood') -RedirectStandardOutput $o -RedirectStandardError $e -WindowStyle Hidden -Wait -PassThru", script);
        Assert.Contains("Get-Content -LiteralPath $o, $e", script);
        Assert.Contains("exit $p.ExitCode", script);
        var doc = System.Xml.Linq.XDocument.Parse(list!);
        var conds = doc.Descendants("FilterCondition").Select(c => (c.Element("TargetPropertyId")!.Value, c.Element("ComparisonMethod")!.Value, c.Element("FilterText")!.Value)).ToList();
        Assert.Equal(new[] { ("RegistryKeyName", "Equals", "{ABCD-1}"), ("DisplayName", "Equals", "Foxit PDF Reader") }, conds);
        Assert.Equal("false", doc.Root!.Element("Filters")!.Element("Filter")!.Element("Exclude")!.Value);
    }

    sealed class ProbeRunner(Action<InstallRequest> seen) : IInstallerRunner
    {
        public Task<InstallOutcome> RunAsync(InstallRequest req, IProgress<InstallProgress> progress, CancellationToken ct)
        { seen(req); return Task.FromResult(new InstallOutcome(InstallStatus.Success, 0, "OK", "1 application(s) were matched")); }
    }

    [Fact]
    public async Task Bcu_success_needs_the_entry_gone_and_a_missing_bcu_is_reported()
    {
        var rows = new List<InstalledApp> { Row("\"C:\\a\\u.exe\"") };
        var slept = new List<TimeSpan>();
        var stay = Mk(new FakeRunner(), _ => true, (t, _) => { slept.Add(t); return Task.CompletedTask; });
        var o = await stay.UninstallAsync(KPkg(InstallerKind.Nsis), rows, "u", Hw, NoProgress, CancellationToken.None);
        Assert.Equal(InstallStatus.Failed, o.Status);
        Assert.Equal("Gỡ chưa hoàn tất", o.Message);
        Assert.Equal(30, slept.Count); // 60 s budget, 2 s steps

        var polls = 0;
        var gone = Mk(new FakeRunner { Outcome = new InstallOutcome(InstallStatus.Failed, 1, "x") }, _ => ++polls < 3, (_, _) => Task.CompletedTask);
        Assert.Equal(InstallStatus.Success, (await gone.UninstallAsync(KPkg(InstallerKind.Nsis), rows, "u", Hw, NoProgress, CancellationToken.None)).Status);

        File.Delete(_bcu);
        var runner = new FakeRunner();
        var missing = await Mk(runner).UninstallAsync(KPkg(InstallerKind.Nsis), rows, "u", Hw, NoProgress, CancellationToken.None);
        Assert.Equal((InstallStatus.Failed, Strings.BcuMissing), (missing.Status, missing.Message));
        Assert.Empty(runner.Requests);
    }

    [Fact]
    public async Task Two_versions_side_by_side_only_the_packages_own_version_is_removed()
    {
        // The name rule matches both "PN 3" and "PN 2": removing package 2.0 must never take 3.0 instead.
        string? list = null;
        var reg = new FakeRegistry();
        var svc = new UninstallService(new Repo(), new InstallMarker(reg, reg),
            _ => new ProbeRunner(r => list = File.ReadAllText(Path.Combine(Path.GetDirectoryName(r.InstallerPath)!, "go.bcul"))),
            _ => false, (_, _) => Task.CompletedTask, workspaceFactory: Ws, bcuConsole: _bcu);
        var pn3 = new InstalledApp("PN", "3.0.1", "{PN-3}", true, false, "\"C:\\pn3\\un.exe\"");
        var pn2 = new InstalledApp("PN", "2.0.5", "{PN-2}", true, false, "\"C:\\pn2\\un.exe\"");
        var both = new List<InstalledApp> { pn3, pn2 };

        var o = await svc.UninstallAsync(Pkg(InstallerType.Exe) with { Version = "2.0.5" }, both, "u", Hw, NoProgress, CancellationToken.None);
        Assert.Equal(InstallStatus.Success, o.Status);
        Assert.Contains("<FilterText>{PN-2}</FilterText>", list);
        Assert.DoesNotContain("{PN-3}", list);

        // Neither installed entry is this package's version: nothing to remove rather than a guess.
        Assert.False(svc.CanUninstall(Pkg(InstallerType.Exe) with { Version = "4.0" }, both));
        // One entry only: that is the app, even when the package writes its version differently.
        Assert.True(svc.CanUninstall(Pkg(InstallerType.Exe) with { Version = "2.0" }, new List<InstalledApp> { pn2 }));
    }

    [Fact]
    public async Task A_bundle_is_targeted_by_its_visible_entry_not_a_hidden_child()
    {
        string? list = null;
        var reg = new FakeRegistry();
        var svc = new UninstallService(new Repo(), new InstallMarker(reg, reg),
            _ => new ProbeRunner(r => list = File.ReadAllText(Path.Combine(Path.GetDirectoryName(r.InstallerPath)!, "go.bcul"))),
            a => a.KeyName == "{5F1E}", (_, _) => Task.CompletedTask, workspaceFactory: Ws, bcuConsole: _bcu);   // the child stays, as in real life
        var child = new InstalledApp(".NET Desktop Runtime", "8.0.11", "{5F1E}", true, false, "MsiExec.exe /X" + G, SystemComponent: true);
        var bundle = new InstalledApp(".NET Desktop Runtime", "8.0.11", "{de6c}", false, false, null, "\"C:\\c\\runtime.exe\" /uninstall /quiet");
        var o = await svc.UninstallAsync(KPkg(InstallerKind.Burn) with { Version = "8.0.11" }, new List<InstalledApp> { child, bundle }, "u", Hw, NoProgress, CancellationToken.None);
        Assert.Equal(InstallStatus.Success, o.Status);
        Assert.Contains("<FilterText>{de6c}</FilterText>", list);
    }

    sealed class BlobRepo(string root) : IRepositorySource
    {
        public Catalog Catalog => Catalog.Empty();
        public Task<Stream> OpenPackageBlobAsync(PackageEntry pkg, CancellationToken ct) =>
            Task.FromResult<Stream>(File.OpenRead(Path.Combine(root, "vault", "packages", pkg.BlobFile)));
        public Task<Stream> OpenDocBlobAsync(PackageEntry pkg, string docName, CancellationToken ct) => throw new NotSupportedException();
        public Task<byte[]> GetPackageKeyAsync(PackageEntry pkg, CancellationToken ct) => Task.FromResult(Convert.FromBase64String(pkg.KeyB64));
        public Task<byte[]> GetDocsKeyAsync(PackageEntry pkg, CancellationToken ct) => throw new NotSupportedException();
        public void WriteLog(LogEntry entry) { }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Script_package_uninstall_runs_the_script_from_a_workspace_that_is_deleted(bool withScript)
    {
        var src = Path.Combine(_tmp, "src"); var vault = Path.Combine(_tmp, "vault-root"); var ran = Path.Combine(_tmp, "ran.txt");
        Directory.CreateDirectory(Path.Combine(src, "scripts"));
        File.WriteAllText(Path.Combine(src, "scripts", "main.cmd"), "@exit /b 0");
        File.WriteAllText(Path.Combine(src, "scripts", "un.cmd"), $"@echo done> \"{ran}\"\r\n@exit /b 0");
        File.WriteAllText(Path.Combine(src, "manifest.json"), "{ \"id\": \"p1\", \"name\": \"S\", \"version\": \"1.0\", \"installer_type\": \"script\", \"installer_file\": \"main.cmd\""
            + (withScript ? ", \"uninstall_script\": \"un.cmd\"" : "") + " }");
        var pkg = Installer.Core.Vault.PackageBuilder.Build(src, vault);
        Assert.Equal(withScript ? "un.cmd" : null, pkg.UninstallScript);

        var reg = new FakeRegistry();
        reg.AddKey(RegistryHive.LocalMachine, RegistryView.Registry64, MarkerKey, new() { ["Version"] = "1.0" });
        TempWorkspace? ws = null;
        var svc = new UninstallService(new BlobRepo(vault), new InstallMarker(reg, reg), _ => new FakeRunner(),
            workspaceFactory: () => ws = TempWorkspace.Create(Path.Combine(Path.GetTempPath(), "SItest_ws", "work")));
        // without an uninstall script (and no Uninstall entry) nothing could run: never "Đã gỡ", the marker stays
        Assert.Equal(withScript, svc.CanUninstall(pkg, None));
        var o = await svc.UninstallAsync(pkg, None, "u", Hw, NoProgress, CancellationToken.None);
        Assert.Equal(withScript ? InstallStatus.Success : InstallStatus.Blocked, o.Status);
        if (!withScript) Assert.Equal(Strings.NoUninstall, o.Message);
        Assert.Equal(withScript, File.Exists(ran));
        Assert.Equal(withScript, ws != null);
        if (ws != null) Assert.True(ws.Deleted);
        Assert.Equal(!withScript, MarkerExists(reg));
    }

    [Fact]
    public async Task Script_package_uninstall_progress_never_says_script()
    {
        var src = Path.Combine(_tmp, "src"); var vault = Path.Combine(_tmp, "vault-root");
        Directory.CreateDirectory(Path.Combine(src, "scripts"));
        File.WriteAllText(Path.Combine(src, "scripts", "main.cmd"), "@exit /b 0");
        File.WriteAllText(Path.Combine(src, "scripts", "un.cmd"), "@exit /b 0");
        File.WriteAllText(Path.Combine(src, "manifest.json"), "{ \"id\": \"p1\", \"name\": \"S\", \"version\": \"1.0\", \"installer_type\": \"script\", \"installer_file\": \"main.cmd\", \"uninstall_script\": \"un.cmd\" }");
        var pkg = Installer.Core.Vault.PackageBuilder.Build(src, vault);
        var reg = new FakeRegistry();
        var svc = new UninstallService(new BlobRepo(vault), new InstallMarker(reg, reg), _ => new FakeRunner(),
            workspaceFactory: () => TempWorkspace.Create(Path.Combine(Path.GetTempPath(), "SItest_ws", "work")));
        var p = new SyncProgress();
        Assert.Equal(InstallStatus.Success, (await svc.UninstallAsync(pkg, None, "u", Hw, p, CancellationToken.None)).Status);
        Assert.Contains("Đang gỡ…", p.Steps);
        Assert.DoesNotContain("Đang chạy script", p.Steps);
    }

    [Fact]
    public async Task Script_package_without_uninstall_script_removes_its_Uninstall_entry_through_bcu()
    {
        string? list = null;
        var reg = new FakeRegistry();
        var svc = new UninstallService(new Repo(), new InstallMarker(reg, reg),
            _ => new ProbeRunner(r => list = File.ReadAllText(Path.Combine(Path.GetDirectoryName(r.InstallerPath)!, "go.bcul"))),
            _ => false, (_, _) => Task.CompletedTask, workspaceFactory: Ws, bcuConsole: _bcu);
        var kes = new InstalledApp("Kaspersky Endpoint Security", "12.1", "{KES}", true, false);
        var o = await svc.UninstallAsync(Pkg(InstallerType.Script), new List<InstalledApp> { kes }, "u", Hw, NoProgress, CancellationToken.None);
        Assert.Equal(InstallStatus.Success, o.Status);
        Assert.Contains("<FilterText>{KES}</FilterText>", list);
    }

    [Fact]
    public async Task Zip_uninstall_runs_its_uninstall_script_first_then_deletes_the_folder()
    {
        var src = Path.Combine(_tmp, "src"); var vault = Path.Combine(_tmp, "vault-root"); var ran = Path.Combine(_tmp, "ran.txt");
        var target = Path.Combine(_tmp, "Dự án 1", "UniKey");
        Directory.CreateDirectory(Path.Combine(src, "installer")); Directory.CreateDirectory(Path.Combine(src, "scripts"));
        using (var z = System.IO.Compression.ZipFile.Open(Path.Combine(src, "installer", "app.zip"), System.IO.Compression.ZipArchiveMode.Create))
            using (var w = new StreamWriter(z.CreateEntry("UniKeyNT.exe").Open())) w.Write("x");
        // The script still sees the folder: it runs before the delete.
        File.WriteAllText(Path.Combine(src, "scripts", "un.cmd"), $"@if exist \"{target}\" echo done> \"{ran}\"" + "\r\n@exit /b 0");
        File.WriteAllText(Path.Combine(src, "manifest.json"), System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string>
            { ["id"] = "p1", ["name"] = "UniKey", ["version"] = "1.0", ["installer_type"] = "zip", ["installer_file"] = "app.zip",
              ["target_dir"] = target, ["uninstall_script"] = "un.cmd" }));
        var pkg = Installer.Core.Vault.PackageBuilder.Build(src, vault);
        Directory.CreateDirectory(target);

        var reg = new FakeRegistry();
        reg.AddKey(RegistryHive.LocalMachine, RegistryView.Registry64, MarkerKey, new() { ["Version"] = "1.0" });
        var svc = new UninstallService(new BlobRepo(vault), new InstallMarker(reg, reg), _ => new FakeRunner(),
            workspaceFactory: () => TempWorkspace.Create(Path.Combine(Path.GetTempPath(), "SItest_ws", "work")));
        var o = await svc.UninstallAsync(pkg, None, "u", Hw, NoProgress, CancellationToken.None);

        Assert.Equal(InstallStatus.Success, o.Status);
        Assert.True(File.Exists(ran));
        Assert.False(Directory.Exists(target));
    }

    [Fact]
    public async Task Zip_uninstall_deletes_the_recorded_folder_not_an_edited_target_dir()
    {
        var (svc, _, _, reg) = Make();
        var parent = Path.Combine(_tmp, "Tools");
        var installed = Path.Combine(parent, "A");
        var other = Path.Combine(parent, "Khac");
        Directory.CreateDirectory(installed);
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "giu.txt"), "x");
        reg.SetString(RegistryHive.LocalMachine, RegistryView.Registry64, MarkerKey, "TargetDir", installed);

        var o = await svc.UninstallAsync(Pkg(InstallerType.Zip, parent), None, "u", Hw, NoProgress, CancellationToken.None);
        Assert.Equal(InstallStatus.Success, o.Status);
        Assert.False(Directory.Exists(installed));
        Assert.True(File.Exists(Path.Combine(other, "giu.txt")));
    }

    (UninstallService, Repo) MkRemove(FakeRunner runner, Func<InstalledApp, bool> exists)
    {
        var reg = new FakeRegistry(); var repo = new Repo();
        return (new UninstallService(repo, new InstallMarker(reg, reg), _ => runner, exists, (_, _) => Task.CompletedTask,
            workspaceFactory: Ws, bcuConsole: _bcu), repo);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task The_console_text_of_BCU_is_logged_only_for_a_failure(bool keyStays, bool logged)
    {
        var runner = new FakeRunner { Outcome = new(InstallStatus.Success, 0, "OK", "Bulk Crap Uninstaller console output") };
        var (svc, repo) = MkRemove(runner, _ => keyStays);
        await svc.RemoveEntryAsync(Pkg(InstallerType.Exe), new("App", "0.9", "K", true, false), "u", Hw, NoProgress, default);
        Assert.Equal(logged, Assert.Single(repo.Logs).Detail!.Contains("Bulk Crap"));
    }

    [Fact]
    public async Task RemoveEntry_fails_when_the_key_stays_and_logs_the_rows_version()
    {
        var runner = new FakeRunner();
        var (svc, repo) = MkRemove(runner, _ => true);
        var o = await svc.RemoveEntryAsync(Pkg(InstallerType.Exe), new("App", "0.9", "K", true, false), "u", Hw, NoProgress, default);
        Assert.Equal(InstallStatus.Failed, o.Status);
        Assert.Equal(Strings.UninstallIncomplete, o.Message);
        var l = Assert.Single(repo.Logs);
        Assert.Equal("uninstall", l.Action);
        Assert.Equal("0.9", l.PackageVersion);
    }

    [Fact]
    public async Task RemoveEntry_refuses_per_user_and_marker_rows_without_running_anything()
    {
        var runner = new FakeRunner();
        var (svc, _) = MkRemove(runner, _ => false);
        var o1 = await svc.RemoveEntryAsync(Pkg(InstallerType.Exe), new("App", "0.9", "K", true, true), "u", Hw, NoProgress, default);
        var o2 = await svc.RemoveEntryAsync(Pkg(InstallerType.Exe), new("App", "0.9", "marker:p1", true, false, IsMarker: true), "u", Hw, NoProgress, default);
        Assert.Equal(InstallStatus.Blocked, o1.Status);
        Assert.Equal(InstallStatus.Blocked, o2.Status);
        Assert.Empty(runner.Requests);
    }

    [Fact]
    public async Task RemoveEntry_cancelled_is_logged_then_rethrown()
    {
        var runner = new FakeRunner { Throw = new OperationCanceledException() };
        var (svc, repo) = MkRemove(runner, _ => true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            svc.RemoveEntryAsync(Pkg(InstallerType.Exe), new("App", "0.9", "K", true, false), "u", Hw, NoProgress, default));
        Assert.Single(repo.Logs);
    }

    sealed class SyncProgress : IProgress<InstallProgress>
    {
        public List<string> Steps { get; } = new();
        public void Report(InstallProgress v) => Steps.Add(v.Step);
    }

    sealed class ChattyRunner : IInstallerRunner
    {
        public Task<InstallOutcome> RunAsync(InstallRequest req, IProgress<InstallProgress> progress, CancellationToken ct)
        {
            progress.Report(new InstallProgress(null, "Đang chạy script"));
            return Task.FromResult(new InstallOutcome(InstallStatus.Success, 0, "OK"));
        }
    }

    static readonly InstalledApp Winrar = new("WinRAR 7.01 (64-bit)", "7.01", "WinRAR archiver", true, false);

    [Fact]
    public async Task RemoveProgram_logs_one_entry_named_by_the_program()
    {
        var (svc, repo) = MkRemove(new FakeRunner(), _ => false);
        var o = await svc.RemoveProgramAsync(Winrar, "u", Hw, NoProgress, default);
        Assert.Equal(InstallStatus.Success, o.Status);
        var l = Assert.Single(repo.Logs);
        Assert.Equal("uninstall", l.Action);
        Assert.Equal("WinRAR 7.01 (64-bit)", l.PackageId);
        Assert.Equal("7.01", l.PackageVersion);
        Assert.Equal(InstallStatus.Success.ToString(), l.Status);
        Assert.StartsWith(Strings.Uninstalled, l.Detail);
    }

    [Fact]
    public async Task RemoveProgram_logs_failure_once()
    {
        var (svc, repo) = MkRemove(new FakeRunner(), _ => true);
        var o = await svc.RemoveProgramAsync(Winrar, "u", Hw, NoProgress, default);
        Assert.Equal(InstallStatus.Failed, o.Status);
        Assert.Equal(Strings.UninstallIncomplete, o.Message);
        Assert.Single(repo.Logs);
    }

    [Fact]
    public async Task Bcu_progress_never_says_script()
    {
        var reg = new FakeRegistry();
        var svc = new UninstallService(new Repo(), new InstallMarker(reg, reg), _ => new ChattyRunner(), _ => false, (_, _) => Task.CompletedTask,
            workspaceFactory: Ws, bcuConsole: _bcu);
        var p1 = new SyncProgress(); var p2 = new SyncProgress();
        await svc.RemoveEntryAsync(Pkg(InstallerType.Exe), new("App", "0.9", "K", true, false), "u", Hw, p1, default);
        await svc.RemoveProgramAsync(Winrar, "u", Hw, p2, default);
        foreach (var steps in new[] { p1.Steps, p2.Steps })
        {
            Assert.NotEmpty(steps);
            Assert.All(steps, t => Assert.Contains(t, new[] { "Đang gỡ…", "Đang dọn file còn sót…" }));
        }
    }
}
