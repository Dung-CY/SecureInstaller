using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using Installer.Core.Drivers;
using Installer.Core.Install;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Repository;
using Installer.Core.Scanning;
using Installer.Core.Vault;
using Xunit;

namespace Installer.Core.Tests.Drivers;

public class DriverExportTests : IDisposable
{
    static readonly DateTimeOffset T0 = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);
    static readonly HardwareInfo Hw = new("HOST1", null, null, "BIOS1", new(), new(), new(), new());

    readonly string _tmp = Path.Combine(Path.GetTempPath(), "SI_drvexp_" + Guid.NewGuid().ToString("N"));
    readonly string _root, _usb;
    readonly VaultSession _session;
    readonly Repo _repo;
    readonly List<TempWorkspace> _ws = new();
    long? _free;

    public DriverExportTests()
    {
        _root = Path.Combine(_tmp, "Kho Dự án");
        _usb = Path.Combine(_tmp, "USB của tôi");
        Directory.CreateDirectory(_usb);
        VaultStore.Create(_root, "admin", "pw-1");
        _session = VaultStore.Open(_root).Unlock("admin", "pw-1", T0);
        _repo = new Repo(new PortableRepositorySource(_session, new EncryptedLog(_root, _session.Store.Meta.VaultId, _session.VaultKey, false, Path.Combine(_tmp, "fb"))));
    }

    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }

    /// <summary>The real folder repository, with the log kept and a hook before each blob.</summary>
    sealed class Repo(PortableRepositorySource inner) : IRepositorySource
    {
        public List<LogEntry> Logs { get; } = new();
        public List<string> Opened { get; } = new();
        public Action<PackageEntry> OnOpen = _ => { };
        public Catalog Catalog => inner.Catalog;
        public Task<Stream> OpenPackageBlobAsync(PackageEntry pkg, CancellationToken ct) { Opened.Add(pkg.Id); OnOpen(pkg); return inner.OpenPackageBlobAsync(pkg, ct); }
        public Task<Stream> OpenDocBlobAsync(PackageEntry pkg, string docName, CancellationToken ct) => inner.OpenDocBlobAsync(pkg, docName, ct);
        public Task<byte[]> GetPackageKeyAsync(PackageEntry pkg, CancellationToken ct) => inner.GetPackageKeyAsync(pkg, ct);
        public Task<byte[]> GetDocsKeyAsync(PackageEntry pkg, CancellationToken ct) => inner.GetDocsKeyAsync(pkg, ct);
        public void WriteLog(LogEntry entry) { Logs.Add(entry); inner.WriteLog(entry); }
    }

    /// <summary>Reports on the export's own thread, so a test can break things at an exact moment.</summary>
    sealed class Sync(Action<InstallProgress> on) : IProgress<InstallProgress> { public void Report(InstallProgress v) => on(v); }

    /// <summary>A driver whose folder also holds x64\ and x86\ parts.</summary>
    (DriverInfo Info, string Folder) Add(string name = "HP LaserJet 1020", string seed = "a")
    {
        var dir = DriverFixture.Folder(_tmp, new() { ["hp.inf"] = DriverFixture.PrinterInf().Replace("HP LaserJet 1020", name) }, "hpdrv.dll");
        File.WriteAllText(Path.Combine(dir, "hp.cat"), "cat " + seed);
        foreach (var arch in new[] { "x64", "x86" })
        {
            Directory.CreateDirectory(Path.Combine(dir, arch));
            File.WriteAllBytes(Path.Combine(dir, arch, "big.dl_"), Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat(seed + arch, 60_000))));
        }
        return (new VaultAdmin(_session).AddDriver(dir, DriverFixture.MsCat), dir);
    }

    DriverExport Export(params string[] protectedRoots) => new(_repo, () =>
    {
        var ws = TempWorkspace.Create(Path.Combine(Path.GetTempPath(), "SItest_ws", "work"));
        _ws.Add(ws);
        return ws;
    }, protectedRoots) { FreeBytes = p => p.StartsWith(_usb) ? _free : null };

    Task<List<DriverExportResult>> Run(IEnumerable<string> ids, string? target = null, Action<InstallProgress>? on = null, CancellationToken ct = default, DriverExport? x = null) =>
        (x ?? Export()).ExportAsync(ids.ToList(), target ?? _usb, "lan", Hw, new Sync(on ?? (_ => { })), ct);

    async Task<DriverExportResult> One(string id, string? target = null, Action<InstallProgress>? on = null, CancellationToken ct = default, DriverExport? x = null) =>
        Assert.Single(await Run([id], target, on, ct, x));

    string Base => Path.Combine(_usb, DriverExport.FolderName);
    string[] Folders() => Directory.Exists(Base) ? Directory.GetDirectories(Base).Select(d => Path.GetFileName(d)!).Order().ToArray() : [];

    static Dictionary<string, string> Content(string dir) => Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
        .Where(f => Path.GetFileName(f) != DriverExport.InstallerName)
        .ToDictionary(f => Path.GetRelativePath(dir, f), DriverFixture.Sha);

    void NothingLeft(DriverExportResult r, string? message = null)
    {
        Assert.Equal(DriverExportState.Failed, r.State);
        Assert.Null(r.Folder);
        if (message != null) Assert.Equal(message, r.Message);
        Assert.False(Directory.Exists(Base));
        Assert.All(_ws, w => Assert.True(w.Deleted));
    }

    // ---- what is written ----

    [Fact]
    public async Task Exports_the_packed_folder_with_its_installer_and_the_guide()
    {
        var (d, src) = Add();
        var seen = new List<InstallProgress>();
        var r = await One(d.PackageId, on: seen.Add);

        var dir = Path.Combine(Base, "HP LaserJet 1020");
        Assert.Equal((DriverExportState.Done, dir, "HP LaserJet 1020"), (r.State, r.Folder, r.Name));
        Assert.Equal(Content(src), Content(dir));
        Assert.True(File.Exists(Path.Combine(dir, DriverExport.InstallerName)));
        Assert.True(File.Exists(Path.Combine(Base, DriverGuide.FileName)));
        Assert.Equal(["HP LaserJet 1020"], Folders());
        Assert.Equal(100, seen[^1].Percent);
        Assert.Equal((null, "Đang tải 1/1: HP LaserJet 1020"), (seen[0].Percent, seen[0].Step));   // the fetch has no percent: a moving bar
        Assert.All(seen.Skip(1), s => Assert.NotNull(s.Percent));
        Assert.Equal(seen.Select(s => s.Percent).Order(), seen.Select(s => s.Percent));
        Assert.True(Assert.Single(_ws).Deleted);
        var log = Assert.Single(_repo.Logs);
        Assert.Equal(("driver-export", d.PackageId, "Success", "lan", "HOST1"), (log.Action, log.PackageId, log.Status, log.Username, log.Hostname));
        Assert.Contains(dir, log.Detail);
        Assert.Equal("Tải driver ra ngoài", Strings.DriverExportLabel);
    }

    [Fact]
    public async Task A_package_that_is_no_driver_never_leaves_the_vault()
    {
        var (d, _) = Add();
        var app = _session.Catalog.Packages.Single() with { Id = "unikey" };
        var fake = _session.Catalog.Packages.Single() with { Id = "drv-0123456789ab" };   // drv- name, but no Drivers entry
        _session.Catalog.Packages.Add(app);
        _session.Catalog.Packages.Add(fake);
        var r = await Run(["unikey", "drv-0123456789ab", @"..\x", d.PackageId]);
        Assert.All(r.Take(3), x => Assert.Equal((DriverExportState.Failed, Strings.DriverExportNotDriver), (x.State, x.Message)));
        Assert.Equal(DriverExportState.Done, r[3].State);
        Assert.Equal([d.PackageId], _repo.Opened);
        Assert.Equal(["HP LaserJet 1020"], Folders());
    }

    [Fact]
    public async Task One_damaged_driver_does_not_stop_the_others()
    {
        var (a, _) = Add("Máy A", "a"); var (b, _) = Add("Máy B", "b"); var (c, _) = Add("Máy C", "c");
        var blob = Path.Combine(_root, "vault", "packages", _session.Catalog.Packages.Single(p => p.Id == b.PackageId).BlobFile);
        var bytes = File.ReadAllBytes(blob); bytes[^1] ^= 1; File.WriteAllBytes(blob, bytes);
        var r = await Run([a.PackageId, b.PackageId, c.PackageId]);
        Assert.Equal([DriverExportState.Done, DriverExportState.Failed, DriverExportState.Done], r.Select(x => x.State));
        Assert.Equal(Strings.PackageCorrupt, r[1].Message);
        Assert.Equal(["Máy A", "Máy C"], Folders());
        Assert.Equal(["Success", "Failed", "Success"], _repo.Logs.Select(l => l.Status));
    }

    // ---- an earlier export, foreign folders, leftovers ----

    [Fact]
    public async Task Exporting_again_overwrites_and_keeps_files_the_user_added()
    {
        var (d, src) = Add();
        var dir = (await One(d.PackageId)).Folder!;
        File.WriteAllText(Path.Combine(dir, "hp.inf"), "damaged");
        File.SetAttributes(Path.Combine(dir, "hp.inf"), FileAttributes.ReadOnly);
        File.Delete(Path.Combine(dir, "x64", "big.dl_"));
        Directory.CreateDirectory(Path.Combine(dir, "riêng"));
        File.WriteAllText(Path.Combine(dir, "riêng", "ghi chú.txt"), "của tôi");
        File.SetAttributes(Path.Combine(dir, "riêng", "ghi chú.txt"), FileAttributes.Hidden);

        Assert.Equal(dir, (await One(d.PackageId)).Folder);
        Assert.Equal(["HP LaserJet 1020"], Folders());
        Assert.Equal("của tôi", File.ReadAllText(Path.Combine(dir, "riêng", "ghi chú.txt")));
        File.SetAttributes(Path.Combine(dir, "riêng", "ghi chú.txt"), FileAttributes.Normal);
        Directory.Delete(Path.Combine(dir, "riêng"), true);
        Assert.Equal(Content(src), Content(dir));
    }

    [Fact]
    public async Task A_folder_that_is_not_ours_is_left_alone()
    {
        var (d, _) = Add();
        var foreign = Path.Combine(Base, "HP LaserJet 1020");
        Directory.CreateDirectory(foreign);
        File.WriteAllText(Path.Combine(foreign, "hp.inf"), "của người khác");
        for (var i = 0; i < 2; i++) Assert.Equal(Path.Combine(Base, "HP LaserJet 1020 - 2"), (await One(d.PackageId)).Folder);
        Assert.Equal("của người khác", File.ReadAllText(Path.Combine(foreign, "hp.inf")));
        Assert.Equal(["HP LaserJet 1020", "HP LaserJet 1020 - 2"], Folders());
    }

    [Fact]
    public async Task Two_drivers_of_one_model_get_two_folders_and_keep_them()
    {
        var (a, srcA) = Add(seed: "a"); var (b, srcB) = Add(name: "hp laserjet 1020", seed: "b");
        await Run([a.PackageId, b.PackageId]);
        var r = await Run([b.PackageId, a.PackageId]);   // the other order still finds each one's own folder
        Assert.Equal(2, Folders().Length);
        Assert.Equal(Content(srcB), Content(r[0].Folder!));
        Assert.Equal(Content(srcA), Content(r[1].Folder!));
    }

    [Fact]
    public async Task Leftovers_of_a_crash_are_cleaned()
    {
        var (d, src) = Add();
        var dir = (await One(d.PackageId)).Folder!;
        // Crash between the two renames: the old copy is parked, the new one unfinished; another driver's unfinished copy lies there too.
        Directory.Move(dir, Path.Combine(Base, d.PackageId + ".old"));
        foreach (var p in new[] { d.PackageId + ".part", "drv-0123456789ab.part", "của tôi.part" })
        {
            Directory.CreateDirectory(Path.Combine(Base, p));
            File.WriteAllText(Path.Combine(Base, p, "nua.dll"), "x");
        }
        Assert.Equal(dir, (await One(d.PackageId)).Folder);
        Assert.Equal(Content(src), Content(dir));
        Assert.Equal(["HP LaserJet 1020", "của tôi.part"], Folders().Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Picking_the_export_folder_itself_does_not_nest()
    {
        var (d, _) = Add();
        var dir = (await One(d.PackageId)).Folder;
        Assert.Equal(dir, (await One(d.PackageId, Base)).Folder);
    }

    [Fact]
    public void A_half_emptied_old_copy_keeps_no_startable_installer()
    {
        var (old, dest) = (Path.Combine(_usb, "x.old"), Path.Combine(_usb, "x"));
        Directory.CreateDirectory(old); Directory.CreateDirectory(dest);
        var (inf, cmd) = (Path.Combine(old, "hp.inf"), Path.Combine(old, DriverExport.InstallerName));
        File.WriteAllText(inf, "i"); File.WriteAllText(cmd, "c");
        // The installer cannot go: then the old copy stays whole.
        using (File.Open(cmd, FileMode.Open, FileAccess.Read, FileShare.Read)) DriverExport.Tidy(old, dest, ["hp.inf"]);
        Assert.True(File.Exists(inf) && File.Exists(cmd));
        // Anything else that cannot go stays without it.
        using (File.Open(inf, FileMode.Open, FileAccess.Read, FileShare.Read)) DriverExport.Tidy(old, dest, ["hp.inf"]);
        Assert.True(File.Exists(inf));
        Assert.False(File.Exists(cmd));
        DriverExport.Tidy(old, dest, ["hp.inf"]);
        Assert.False(Directory.Exists(old));
    }

    // ---- the stick: full, read-only, pulled out, cancelled ----

    [Fact]
    public async Task Too_little_space_is_refused_before_any_decrypt()
    {
        var (d, _) = Add();
        _free = 10;
        var r = await One(d.PackageId);
        NothingLeft(r);
        Assert.StartsWith("Thư mục đích không đủ chỗ trống: cần khoảng 1 MB, còn 0 MB", r.Message);
        Assert.Empty(_repo.Opened);
    }

    [Fact]
    public async Task Unpacked_size_is_checked_before_writing()
    {
        var (d, _) = Add();
        _free = _session.Catalog.Packages.Single().BlobSize + 1;   // fits packed, not unpacked
        NothingLeft(await One(d.PackageId));
        Assert.Single(_repo.Opened);
    }

    [Theory]
    [InlineData(112)]
    [InlineData(39)]
    public async Task Disk_full_in_mid_copy_leaves_nothing_and_keeps_the_earlier_export(int win32)
    {
        var (d, src) = Add();
        void Full(InstallProgress p) { if (p.Percent is > 0 and < 100) throw new IOException("full", unchecked((int)0x80070000) | win32); }
        NothingLeft(await One(d.PackageId, on: Full), Strings.DriverExportFull);

        var dir = (await One(d.PackageId)).Folder!;
        Assert.Equal(Strings.DriverExportFull, (await One(d.PackageId, on: Full)).Message);
        Assert.Equal(["HP LaserJet 1020"], Folders());
        Assert.Equal(Content(src), Content(dir));
    }

    [Fact]
    public async Task Read_only_target_gives_the_reason()
    {
        var (d, _) = Add();
        var info = new DirectoryInfo(_usb);
        var deny = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.CreateDirectories | FileSystemRights.CreateFiles, AccessControlType.Deny);
        var acl = info.GetAccessControl(); acl.AddAccessRule(deny); info.SetAccessControl(acl);
        try
        {
            NothingLeft(await One(d.PackageId), Strings.DriverExportReadOnly);
            Assert.Empty(_repo.Opened);   // found before the driver is decrypted
        }
        finally { acl.RemoveAccessRule(deny); info.SetAccessControl(acl); }
    }

    [Fact]
    public async Task Stick_pulled_out_stops_this_and_the_next_driver()
    {
        var (a, _) = Add("Máy A", "a"); var (b, _) = Add("Máy B", "b");
        var pulled = Path.Combine(_tmp, "rút ra");
        _repo.OnOpen = _ => Directory.Move(_usb, pulled);
        var r = await Run([a.PackageId, b.PackageId]);
        Assert.All(r, x => Assert.Equal((DriverExportState.Failed, Strings.DriverExportGone), (x.State, x.Message)));
        Assert.Equal([a.PackageId], _repo.Opened);
        // What stays on the stick has the unfinished name and no installer to start; the next export there removes it.
        Assert.Equal([a.PackageId + ".part"], Directory.GetDirectories(Path.Combine(pulled, DriverExport.FolderName)).Select(Path.GetFileName));
        Assert.Empty(Directory.GetFiles(pulled, DriverExport.InstallerName, SearchOption.AllDirectories));
        _repo.OnOpen = _ => { };
        Assert.Equal(DriverExportState.Done, (await One(b.PackageId, pulled)).State);
        Assert.Equal(["Máy B"], Directory.GetDirectories(Path.Combine(pulled, DriverExport.FolderName)).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Cancel_keeps_finished_drivers_and_drops_the_rest()
    {
        var (a, _) = Add("Máy A", "a"); var (b, _) = Add("Máy B", "b"); var (c, _) = Add("Máy C", "c");
        using var cts = new CancellationTokenSource();
        var r = await Run([a.PackageId, b.PackageId, c.PackageId], on: p => { if (p.Percent > 40) cts.Cancel(); }, ct: cts.Token);
        Assert.Equal([DriverExportState.Done, DriverExportState.Cancelled, DriverExportState.Cancelled], r.Select(x => x.State));
        Assert.Equal(["Máy A"], Folders());
        Assert.All(_ws, w => Assert.True(w.Deleted));
    }

    [Fact]
    public async Task Cancelled_before_the_start_writes_nothing()
    {
        var (d, _) = Add();
        var r = await One(d.PackageId, ct: new CancellationToken(true));
        Assert.Equal((DriverExportState.Cancelled, Strings.DriverExportCancelled), (r.State, r.Message));
        Assert.False(Directory.Exists(Base));
        Assert.Empty(_repo.Opened);
    }

    // ---- where it may be written ----

    [Fact]
    public async Task Refuses_the_program_and_vault_folders_network_and_missing_folders()
    {
        var (d, _) = Add();
        var x = Export(_root.ToUpperInvariant(), Path.GetPathRoot(_tmp)!);   // a drive root as program folder does not block the whole drive
        foreach (var t in new[] { _root, Path.Combine(_root, "vault", "packages") })
            Assert.Equal(Strings.DriverExportInProgram, (await One(d.PackageId, t, x: x)).Message);
        Assert.Equal(Strings.DriverExportGone, (await One(d.PackageId, Path.Combine(_usb, "không có"), x: x)).Message);
        Assert.Equal(Strings.DriverExportUnsafe, (await One(d.PackageId, @"\\?\" + _usb, x: x)).Message);
        Assert.Empty(_repo.Opened);
        Assert.Equal(DriverExportState.Done, (await One(d.PackageId, x: x)).State);
    }

    static void Junction(string link, string to)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{to}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!;
        p.StandardOutput.ReadToEnd(); p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    [Fact]
    public async Task Never_writes_or_deletes_through_a_junction()
    {
        var (d, _) = Add();
        var outside = Path.Combine(_tmp, "ngoài");
        Directory.CreateDirectory(outside);
        Junction(Base, outside);
        Assert.Equal(Strings.DriverExportUnsafe, (await One(d.PackageId)).Message);
        Assert.Empty(Directory.GetFileSystemEntries(outside));
        Directory.Delete(Base);

        var dir = (await One(d.PackageId)).Folder!;
        File.WriteAllText(Path.Combine(outside, "big.dl_"), "giữ");
        Directory.Delete(Path.Combine(dir, "x64"), true);
        Junction(Path.Combine(dir, "x64"), outside);   // planted inside the earlier export
        await One(d.PackageId);
        Assert.Equal("giữ", File.ReadAllText(Path.Combine(outside, "big.dl_")));
    }

    [Fact]
    public async Task Too_long_a_path_is_refused()
    {
        var (d, _) = Add();
        var deep = Path.Combine(_usb, new string('a', 100), new string('b', 100));
        Directory.CreateDirectory(deep);
        Assert.Equal(Strings.DriverExportLongPath, (await One(d.PackageId, deep)).Message);
        Assert.Empty(Directory.GetFileSystemEntries(deep));
    }

    // ---- names and reasons ----

    [Theory]
    [InlineData("Canon LBP2900 / LBP2900B", "Canon LBP2900 LBP2900B")]
    [InlineData(" HP: \"M12a\" <x|y>?* ", "HP M12a x y")]
    [InlineData("Máy in (đỏ) & 100%^!", "Máy in đỏ 100")]
    [InlineData("HP...", "HP")]
    [InlineData("..", "Driver")]
    [InlineData("", "Driver")]
    [InlineData("con", "Driver con")]
    [InlineData("NUL.x", "Driver NUL.x")]
    [InlineData("LPT1 .x", "Driver LPT1 .x")]
    [InlineData("COM²", "Driver COM²")]
    [InlineData("Console 5", "Console 5")]
    public void SafeName_gives_a_folder_every_file_system_takes(string name, string expected) => Assert.Equal(expected, DriverExport.SafeName(name));

    [Fact]
    public void SafeName_is_short()
    {
        var s = DriverExport.SafeName(new string('a', 59) + " bcd");
        Assert.Equal(new string('a', 59), s);
    }

    [Fact]
    public void Reasons_tell_the_stick_from_the_source()
    {
        IOException Io(int code) => new("x", unchecked((int)0x80070000) | code);
        Assert.Equal(Strings.DriverExportReadOnly, DriverExport.Reason(Io(19), true, _usb));
        Assert.Equal(Strings.DriverExportWriteFailed, DriverExport.Reason(Io(1117), true, _usb));
        Assert.Equal(Strings.DriverExportSystemFull, DriverExport.Reason(Io(112), false, _usb));
        Assert.Equal(Strings.ServerUnreachable, DriverExport.Reason(new TaskCanceledException(), false, _usb));   // a network timeout, not the user
        Assert.Equal(Strings.IoError, DriverExport.Reason(Io(2), false, _usb));
    }

    // ---- a driver signed by its maker ----

    [Fact]
    public async Task Export_writes_cert_and_certutil_lines_for_vendor_driver()
    {
        var (whql, _) = Add("Máy WHQL", "w");
        var (cat, thumb) = DriverFixture.RealCat();
        var dir = DriverFixture.Folder(_tmp, new() { ["hp.inf"] = DriverFixture.PrinterInf().Replace("HP LaserJet 1020", "Canon LBP") }, "hpdrv.dll");
        File.Copy(cat, Path.Combine(dir, "hp.cat"));
        var vendor = new VaultAdmin(_session).AddDriver(dir, c => DriverFixture.MsCat(c) with { Microsoft = false, Signer = "CN=Canon Inc.", Thumbprint = thumb });
        Assert.Equal(thumb, vendor.VendorThumbprint);

        var r = await Run([vendor.PackageId, whql.PackageId]);
        Assert.All(r, x => Assert.Equal(DriverExportState.Done, x.State));
        using (var cer = new X509Certificate2(File.ReadAllBytes(Path.Combine(r[0].Folder!, DriverExport.CertName))))
            Assert.Equal(thumb, cer.Thumbprint);
        var s = File.ReadAllText(Path.Combine(r[0].Folder!, DriverExport.InstallerName));
        // certutil -store says "completed successfully" (exit 0) for an absent certificate too: presence is asked of PowerShell
        Assert.Contains(DriverExport.TrustedCheck(thumb) + " >nul 2>&1 || (", s);
        Assert.DoesNotContain("-store TrustedPublisher", s);
        Assert.Contains(@"certutil.exe"" -addstore TrustedPublisher ""%~dp0chu-ky-hang.cer"" >nul && set ""SI_TRUST=1"")", s);
        Assert.Contains($@"if defined SI_TRUST ""%SystemRoot%\System32\certutil.exe"" -delstore TrustedPublisher {thumb} >nul", s);

        Assert.False(File.Exists(Path.Combine(r[1].Folder!, DriverExport.CertName)));
        Assert.DoesNotContain("certutil", File.ReadAllText(Path.Combine(r[1].Folder!, DriverExport.InstallerName)));
    }

    [Fact]
    public async Task Export_of_vendor_driver_whose_cat_lost_the_signer_fails()
    {
        var (d, _) = Add();
        var drv = d with { VendorThumbprint = new string('A', 40) };
        _session.Catalog.Drivers![0] = drv;
        Assert.Equal(Strings.DriverSignerChanged, (await One(d.PackageId)).Message);
    }

    [Theory]
    [InlineData(false, true)]   // not in the store (the real PowerShell check of an absent thumbprint): added, then removed
    [InlineData(true, false)]   // already there (a stub check saying so): left alone
    public void Install_script_removes_only_the_certificate_it_added(bool present, bool added)
    {
        var log = Path.Combine(_tmp, "certutil.log");
        File.WriteAllText(log, "");
        File.WriteAllText(Path.Combine(_tmp, "certutil.cmd"), $"@echo %1 >> \"{log}\"\r\n@exit /b 0\r\n");
        var cmd = StubbedScript("@exit /b 0", thumbprint: "AB12");
        var text = File.ReadAllText(cmd);
        Assert.Contains(DriverExport.TrustedCheck("AB12"), text);
        if (present) text = text.Replace(DriverExport.TrustedCheck("AB12"), $"call \"{Path.Combine(_tmp, "certutil.cmd")}\" -store");
        File.WriteAllText(cmd, text.Replace(@"""%SystemRoot%\System32\certutil.exe""", $"call \"{Path.Combine(_tmp, "certutil.cmd")}\""));
        Assert.DoesNotContain(@"System32\certutil.exe", File.ReadAllText(cmd));   // the stub really replaced it
        var (code, o) = Cmd($"/d /s /c \"\"{cmd}\" admin\"");
        Assert.Equal(0, code);
        Assert.Contains("XONG", o);
        var calls = File.ReadAllLines(log).Select(l => l.Trim()).ToArray();
        Assert.Equal(added ? new[] { "-addstore", "-delstore" } : new[] { "-store" }, calls);
    }

    // ---- CAI-DRIVER.cmd ----

    [Fact]
    public void Install_script_is_ascii_crlf_and_elevates()
    {
        var s = DriverExport.InstallScript("drv-0123456789ab", "hp.inf");
        Assert.All(s, ch => Assert.True(ch < 128));
        Assert.DoesNotContain("\n", s.Replace("\r\n", ""));
        Assert.Contains("-Verb RunAs", s);
        Assert.Contains(@"""%SystemRoot%\System32\pnputil.exe"" /add-driver ""%SI_INF%"" /install", s);
    }

    /// <summary>Writes the script beside two drivers in a folder cmd.exe finds hard, with a stub in place of pnputil: no driver is touched.</summary>
    string StubbedScript(string pnputil, string folder = "Dự án (1) & 2", string main = "hp.inf", string? thumbprint = null)
    {
        var dir = Path.Combine(_tmp, folder);
        Directory.CreateDirectory(Path.Combine(dir, "x86"));
        foreach (var f in new[] { "hp.inf", "máy scan.inf", "x.info", @"x86\old.inf" }) File.WriteAllText(Path.Combine(dir, f), "");
        File.WriteAllText(Path.Combine(_tmp, "stub.cmd"), $"@echo GOT %*\r\n{pnputil}\r\n");
        // Elevation is replaced too: "no rights yet", and the restart without the Windows prompt.
        var script = DriverExport.InstallScript("drv-0123456789ab", main, thumbprint: thumbprint)
            .Replace(@"""%SystemRoot%\System32\pnputil.exe""", $"call \"{Path.Combine(_tmp, "stub.cmd")}\"")
            .Replace("fltmc.exe", "khong-co.exe").Replace("-Verb RunAs", "-NoNewWindow -Wait");
        Assert.DoesNotContain("pnputil.exe", script);
        Assert.DoesNotContain("RunAs", script);
        var cmd = Path.Combine(dir, DriverExport.InstallerName);
        File.WriteAllText(cmd, script);
        return cmd;
    }

    (int Exit, string Output) Cmd(string arguments)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", arguments)
            { CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, WorkingDirectory = _tmp })!;
        p.StandardInput.Close();
        var o = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, o);
    }

    [Theory]
    [InlineData(0, 0, "XONG")]
    [InlineData(3010, 0, "CAN KHOI DONG LAI MAY")]
    [InlineData(5, 5, "ma 5")]
    public void Install_script_hands_every_top_level_inf_to_pnputil(int pnputil, int exit, string says)
    {
        var cmd = StubbedScript($"@exit /b {pnputil}");
        var (code, o) = Cmd($"/d /s /c \"\"{cmd}\" admin\"");
        Assert.Equal(exit, code);
        Assert.Contains(says, o);
        Assert.Contains("GOT /add-driver \"hp.inf\" /install", o);
        Assert.Equal(2, o.Split("GOT ").Length - 1);
        Assert.Equal(pnputil is 0 or 3010, o.Contains("XONG"));
    }

    [Fact]
    public void Install_script_never_says_done_when_no_device_took_the_driver()
    {
        var (code, o) = Cmd($"/d /s /c \"\"{StubbedScript("@exit /b 259")}\" admin\"");
        Assert.Equal(0, code);
        Assert.Contains("DA THEM DRIVER, nhung chua co thiet bi nao nhan. Hay bat nguon, rut cap USB roi cam lai. Neu van khong nhan: co the sai driver, hay bao quan tri.", o);
        Assert.DoesNotContain("XONG", o);
        // One .inf taken by the device is enough.
        (_, o) = Cmd($"/d /s /c \"\"{StubbedScript("@if /i %2==\"hp.inf\" exit /b 0\r\n@exit /b 259")}\" admin\"");
        Assert.Contains("XONG", o);
    }

    [Theory]
    [InlineData("hp.inf", "hp.inf")]
    [InlineData("HP.INF", "HP.INF")]
    [InlineData("a%b.inf", "k")]    // a name cmd.exe would change: plain alphabetical order
    [InlineData("gone.inf", "k")]
    public void Install_script_sends_the_main_inf_last(string main, string last)
    {
        var (code, o) = Cmd($"/d /s /c \"\"{StubbedScript("@exit /b 0", main: main)}\" admin\"");
        Assert.Equal(0, code);
        Assert.Equal(2, o.Split("GOT ").Length - 1);
        Assert.StartsWith($"/add-driver \"{(last == "k" ? "m" : last)}", o.Split("GOT ")[^1]);
    }

    [Fact]
    public void Install_script_stays_open_with_a_hint_when_the_elevated_window_cannot_find_it()
    {
        var cmd = StubbedScript("@exit /b 0", "a %OS% b");   // like a mapped drive: the path means something else after the restart
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", @"/d /c .\" + DriverExport.InstallerName)
            { CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, WorkingDirectory = Path.GetDirectoryName(cmd) })!;
        p.StandardInput.Close();
        var o = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.Contains("Hay chep thu muc driver vao o C roi chay lai", o);
        Assert.DoesNotContain("GOT ", o);
    }

    [Fact]
    public void Install_script_restarts_itself_whatever_the_path()
    {
        var cmd = StubbedScript("@exit /b 0");
        var (code, o) = Cmd($"/d /s /c \"\"{cmd}\"\"");   // a double click: no argument
        Assert.Equal(0, code);
        Assert.Equal(2, o.Split("GOT ").Length - 1);
        Assert.Contains("XONG", o);
    }

    // ---- the scan app beside a scanner driver ----

    string DataRoot => Path.Combine(_root, DataCopier.FolderName);
    string Target => Path.Combine(_tmp, "dich den");

    DriverExport WithApp(string? unit = null) => new(_repo, () =>
    {
        var ws = TempWorkspace.Create(Path.Combine(Path.GetTempPath(), "SItest_ws", "work"));
        _ws.Add(ws);
        return ws;
    }, []) { FreeBytes = p => p.StartsWith(_usb) ? _free : null, WithScanApp = true, DataRoot = DataRoot, Unit = unit };

    void AddNaps2(string version = "8.6.1", Func<Dictionary<string, object>, Dictionary<string, object>>? change = null)
    {
        var src = Path.Combine(_tmp, "goi " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(src, "installer"));
        File.WriteAllText(Path.Combine(src, "installer", $"naps2-{version}.msi"), "msi " + version);
        var m = new Dictionary<string, object>
        {
            ["id"] = "naps2", ["name"] = "NAPS2", ["version"] = version, ["installer_type"] = "msi", ["installer_file"] = $"naps2-{version}.msi",
            ["silent_args"] = "ALLUSERS=1", ["hidden"] = true, ["data"] = new { target_dir = Target, files = new[] { "*" } },
        };
        File.WriteAllText(Path.Combine(src, "manifest.json"), System.Text.Json.JsonSerializer.Serialize(change?.Invoke(m) ?? m));
        _session.Catalog.Packages.Add(PackageBuilder.Build(src, _session.Store.Root));
    }

    void AddData()
    {
        Directory.CreateDirectory(Path.Combine(DataRoot, "naps2", "components", "fast"));
        File.WriteAllText(Path.Combine(DataRoot, "naps2", "appsettings.xml"), "khoa");
        File.WriteAllText(Path.Combine(DataRoot, "naps2", "components", "fast", "vie.traineddata"), "vie");
    }

    DriverInfo AddScanner()
    {
        var dir = DriverFixture.Folder(_tmp, new() { ["hp.inf"] = DriverFixture.PrinterInf("Image").Replace("HP LaserJet 1020", "Canon DR-C225") }, "hpdrv.dll");
        File.WriteAllText(Path.Combine(dir, "hp.cat"), "cat scan");
        return new VaultAdmin(_session).AddDriver(dir, DriverFixture.MsCat);
    }

    [Fact]
    public async Task The_scan_app_goes_along_and_is_installed_after_the_driver()
    {
        AddNaps2("8.5.0"); AddNaps2("8.10.0"); AddData();
        var r = await One(AddScanner().PackageId, x: WithApp());
        Assert.Equal((DriverExportState.Done, null), (r.State, r.Note));
        Assert.EndsWith(", kèm NAPS2", r.Message);
        Assert.All(_ws, w => Assert.True(w.Deleted));
        var app = Path.Combine(r.Folder!, DriverExport.AppDir);
        Assert.Equal(["naps2-8.10.0.msi"], Directory.GetFiles(Path.Combine(app, "installer")).Select(Path.GetFileName));   // the newest only

        var script = File.ReadAllText(Path.Combine(r.Folder!, DriverExport.InstallerName));
        Assert.All(script, ch => Assert.True(ch < 128));
        Assert.DoesNotContain("\n", script.Replace("\r\n", ""));
        foreach (var (pnputil, msi, says, not, copied) in new[]
        {
            (0, 0, "DA CAI phan mem scan", "CHUA", true), (259, 3010, "CAN KHOI DONG LAI MAY truoc", "CHUA CAI", true),
            (0, 1603, "CHUA CAI DUOC phan mem scan (ma 1603)", "DA CAI", false), (5, 0, "CHUA CAI DUOC driver (ma 5)", "MSI ", false),
        })
        {
            try { Directory.Delete(Target, true); } catch (DirectoryNotFoundException) { }
            File.WriteAllText(Path.Combine(_tmp, "pnp.cmd"), $"@exit /b {pnputil}");
            File.WriteAllText(Path.Combine(_tmp, "msi.cmd"), $"@echo MSI %*\r\n@exit /b {msi}");
            var cmd = Path.Combine(r.Folder!, DriverExport.InstallerName);
            var stubbed = script.Replace(@"""%SystemRoot%\System32\pnputil.exe""", $"call \"{Path.Combine(_tmp, "pnp.cmd")}\"")
                .Replace(@"""%SystemRoot%\System32\msiexec.exe""", $"call \"{Path.Combine(_tmp, "msi.cmd")}\"");
            Assert.DoesNotContain("pnputil.exe", stubbed);
            Assert.DoesNotContain("msiexec.exe", stubbed);
            File.WriteAllText(cmd, stubbed);
            var (_, o) = Cmd($"/d /s /c \"\"{cmd}\" admin\"");
            Assert.Contains(says, o);
            Assert.DoesNotContain(not, o);
            if (pnputil != 5) Assert.Contains(@"phan-mem-scan\installer\naps2-8.10.0.msi"" /qn /norestart ALLUSERS=1", o);
            Assert.Equal(copied, File.Exists(Path.Combine(Target, "appsettings.xml")) && File.Exists(Path.Combine(Target, "components", "fast", "vie.traineddata")));
        }

        // Asked without it the next time: the old copy of the app goes, and the script no longer looks for it.
        Assert.Equal(r.Folder, (await One(_session.Catalog.Drivers![0].PackageId)).Folder);
        Assert.False(Directory.Exists(app));
        Assert.DoesNotContain(DriverExport.AppDir, File.ReadAllText(Path.Combine(r.Folder!, DriverExport.InstallerName)));
    }

    [Fact]
    public async Task A_scan_app_that_cannot_go_along_never_stops_the_driver()
    {
        async Task Alone(string id, string why)
        {
            var r = await One(id, x: WithApp());
            Assert.Equal((DriverExportState.Done, "Chưa kèm phần mềm scan: " + why), (r.State, r.Note));
            Assert.False(Directory.Exists(Path.Combine(r.Folder!, DriverExport.AppDir)));
            Assert.DoesNotContain(DriverExport.AppDir, File.ReadAllText(Path.Combine(r.Folder!, DriverExport.InstallerName)));
            Assert.All(_ws, w => Assert.True(w.Deleted));
        }
        var none = AddScanner();                                    // no NAPS2 in the vault yet
        await Alone(none.PackageId, Strings.DriverExportAppNone);
        new VaultAdmin(_session).RemoveDriver(none.PackageId);

        AddNaps2();
        var d = AddScanner();
        Assert.Equal(DriverExportState.Done, (await One(d.PackageId, x: WithApp())).State);   // DuLieu\naps2 is not there
        Assert.StartsWith("Chưa kèm phần mềm scan: ", _repo.Logs[^1].Detail!.Split(". ", 2)[1]);
        AddData();
        _free = 128 * 1024 * 8;                                     // the driver fits, the app's five files do not
        var small = await One(d.PackageId, x: WithApp());
        Assert.Contains("không đủ chỗ trống", small.Note);
        _free = null;

        foreach (var bad in new (string Key, object Value)[] { ("silent_args", "X=%TEMP%"), ("data", new { target_dir = @"%ProgramFiles%\..\x", files = new[] { "*" } }),
            ("post_actions", new[] { new { type = "copy", src = "a", dst = @"C:\a" } }) })
        {
            _session.Catalog.Packages.RemoveAll(p => p.Id == "naps2");
            AddNaps2(change: m => { m[bad.Key] = bad.Value; return m; });
            await Alone(d.PackageId, "NAPS2 cần SecureInstaller để cài, không chạy từ USB được.");
        }
    }

    [Fact]
    public async Task A_printer_driver_asks_for_no_scan_app()
    {
        AddNaps2(); AddData();
        var (d, src) = Add();
        var r = await One(d.PackageId, x: WithApp());
        Assert.Null(r.Note);
        Assert.Equal(Content(src), Content(r.Folder!));
    }
}
