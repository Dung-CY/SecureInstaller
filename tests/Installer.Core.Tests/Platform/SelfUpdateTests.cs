using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Installer.Core.Crypto;
using Installer.Core.Errors;
using Installer.Core.Platform;
using Installer.Core.Server;
using Installer.Core.Vault;

namespace Installer.Core.Tests.Platform;

/// <summary>Every folder is under the temp folder and nothing is started: the exe's text is its version.</summary>
public class SelfUpdateTests : IDisposable
{
    static readonly string[] Dlls = { "D3DCompiler_47_cor3.dll", "PenImc_cor3.dll", "PresentationNative_cor3.dll", "vcruntime140_cor3.dll", "wpfgfx_cor3.dll" };

    readonly string _tmp = Path.Combine(Path.GetTempPath(), "si-su-" + Guid.NewGuid().ToString("N"), "Dự án 1");
    string Install => Path.Combine(_tmp, "Program Files", "SecureInstaller");
    string Root => Path.Combine(_tmp, "update");
    string Exe => Path.Combine(Install, "SecureInstaller.exe");
    readonly (byte[] Priv, byte[] Pub) _key = CatalogSigner.NewKeyPair();
    readonly List<ProcessStartInfo> _started = new();
    readonly List<Exception> _log = new();
    readonly List<ProcessStartInfo> _checked = new();
    bool _others, _oldExits = true;
    int? _selfCheck = 0;

    public SelfUpdateTests()
    {
        Put(Install, "SecureInstaller.exe", "3.3.0");
        foreach (var d in Dlls) Put(Install, d, "old dll");
        Put(Install, "server.json", Mine = ConfigJson(_key.Pub));
        Put(Install, "tools/BCU/BCU-console.exe", "bcu");
    }

    readonly string Mine;

    static string ConfigJson(byte[] pub) => System.Text.Json.JsonSerializer.Serialize(
        new ServerConfig(new() { "10.0.0.1" }, 8443, "pin", Guid.NewGuid(), Convert.ToBase64String(pub)), Installer.Core.Model.Json.Options);

    public void Dispose() { try { Directory.Delete(Path.GetDirectoryName(_tmp)!, true); } catch { } }

    static void Put(string dir, string rel, string text)
    {
        var p = Path.Combine(dir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
    }

    static string? Ver(string exe) => File.Exists(exe) ? File.ReadAllText(exe) : null;

    UpdateHost Host => new(Install, Root, _started.Add, () => _others, (_, _) => _oldExits)
    {
        Version = Ver, LockName = "SI.Test." + Guid.NewGuid().ToString("N"), RetryFor = TimeSpan.FromMilliseconds(50), Log = _log.Add,
        RunAndWait = (psi, _) => { _checked.Add(psi); return _selfCheck; },
    };

    static byte[] Zip(params (string Name, string Text)[] entries)
    {
        var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var (name, text) in entries)
                using (var w = new StreamWriter(z.CreateEntry(name).Open())) w.Write(text);
        return ms.ToArray();
    }

    static byte[] ReleaseZip(string version, string top = "SecureInstaller/") => Zip(
        Dlls.Select(d => (top + d, "new dll")).Concat(new[]
        {
            (top + "SecureInstaller.exe", version), (top + "HUONG-DAN-SU-DUNG.txt", "guide"), (top + "mau-don-vi.xlsx", "tpl"),
            (top + "tools/SecureInstaller.Packager.exe", "packager"), (top + "Script-mau/a.ps1", "s"),
            (top + "server.json", "theirs"), (top + "random.dll", "r"), (top + "DuLieu/a.txt", "d"),
        }).ToArray());

    static AppRelease Rel(string version, byte[] zip) =>
        new(version, Convert.ToHexString(SHA256.HashData(zip)).ToLowerInvariant(), zip.Length, DateTimeOffset.UtcNow);

    sealed class Server(Func<string, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => Task.FromResult(answer(r.RequestUri!.AbsolutePath));
    }

    static HttpClient Http(Func<string, HttpResponseMessage> answer) => new(new Server(answer)) { BaseAddress = new Uri("https://may-chu/") };

    ServerClient Latest(AppRelease r, byte[]? signer = null) => new(Http(p =>
    {
        Assert.Equal("/api/app/latest", p);
        var (json, sig) = AppRelease.Sign(r, signer ?? _key.Priv);
        return new(HttpStatusCode.OK) { Content = JsonContent.Create(new SignedJson(json, sig)) };
    }));

    ClientState State() => ClientState.Load(_key.Pub, Path.Combine(_tmp, "state"));

    Task<string> Stage(AppRelease r, byte[] served) =>
        SelfUpdate.StageAsync(Http(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(served) }), r, Host, null, default, _ => TimeSpan.Zero);

    async Task<string> Staged(string version = "3.4.0", string top = "SecureInstaller/")
    {
        var zip = ReleaseZip(version, top);
        return await Stage(Rel(version, zip), zip);
    }

    int Run(string staged, string? install = null, string? self = null, string pid = "77") =>
        SelfUpdate.RunApply(new[] { SelfUpdate.ApplyArg, staged, install ?? Install, pid }, self ?? Path.Combine(SelfUpdate.ProgramDir(staged), "SecureInstaller.exe"), Host);

    Dictionary<string, string> Snapshot() => Directory.GetFiles(Install, "*", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllText);

    [Fact]
    public async Task Newer_signed_release_is_offered_and_older_or_equal_is_not()
    {
        var z = ReleaseZip("x");
        Task<AppRelease?> Check(AppRelease r, byte[]? signer = null) => SelfUpdate.CheckAsync(Latest(r, signer), "3.3.0+abc", _key.Pub, State(), default, _log.Add);

        Assert.Null(await Check(Rel("3.2.9", z)));
        Assert.Null(await Check(Rel("3.3.0", z)));
        Assert.Equal("3.10.0", (await Check(Rel("3.10.0", z)))!.Version);
        Assert.Equal("3.10.0", State().AppVersion);
        Assert.Empty(_log);

        Assert.Null(await Check(Rel("3.9.0", z)));                      // newer than this program, but older than one already seen
        Assert.Single(_log);
        Assert.Null(await Check(Rel("9.0.0", z), CatalogSigner.NewKeyPair().Item1));   // another key
        Assert.Equal(2, _log.Count);
        Assert.Equal("3.10.0", State().AppVersion);
    }

    [Fact]
    public async Task The_background_start_takes_a_release_alone_and_opens_nothing()
    {
        var zip = ReleaseZip("3.4.0");
        var rel = Rel("3.4.0", zip);
        var downloads = 0;
        var client = new ServerClient(Http(p =>
        {
            if (p == "/api/presence") return new(HttpStatusCode.NoContent);
            if (p.StartsWith("/api/notices")) return new(HttpStatusCode.NotFound);
            if (p == "/api/app/latest") { var (json, sig) = AppRelease.Sign(rel, _key.Priv); return new(HttpStatusCode.OK) { Content = JsonContent.Create(new SignedJson(json, sig)) }; }
            downloads++;
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) };
        }));
        var hw = new Installer.Core.Scanning.HardwareInfo("PC", null, null, "S1", new(), new(), new(), new());
        var (id, key, dir) = (Guid.NewGuid(), new byte[32], Path.Combine(_tmp, "cache"));
        var pc = new BackgroundPc(() => hw, _ => throw new InvalidOperationException("quét lỗi"), () => [], () => null, () => null, _ => "",
            new(id, key, dir), new(id, key, dir), Path.Combine(dir, "r.json"), null, Path.Combine(dir, "tb"));
        int runs = 0;   // thong-bao.json is locked to SYSTEM/admins: each run gets its own folder
        Task Background() => BackgroundRun.RunAsync(client, ServerConfig.TryLoad(Install)!, pc with { NoticeDir = Path.Combine(dir, "tb" + runs++) }, Host, _log.Add, Path.Combine(_tmp, "state"));

        _others = true;                       // a window is open: downloaded, left for the next run
        await Background();
        Assert.Empty(_started);
        _others = false;
        await Background();
        Assert.Equal(1, downloads);
        Assert.All(_log, e => Assert.Equal("quét lỗi", e.Message));   // the failed scan did not stop it
        var args = Assert.Single(_started).ArgumentList.ToArray();
        Assert.Equal(new[] { SelfUpdate.ApplyArg, Path.Combine(Root, "3.4.0"), Install, Environment.ProcessId.ToString(), SelfUpdate.QuietArg }, args);

        _started.Clear();
        args[3] = "77";
        Assert.Equal(0, SelfUpdate.RunApply(args, Path.Combine(SelfUpdate.ProgramDir(args[1]), "SecureInstaller.exe"), Host));
        Assert.Equal("3.4.0", Ver(Path.Combine(Install, "SecureInstaller.exe")));
        Assert.Empty(_started);
        Assert.False(Directory.Exists(args[1]));   // the unpacked release (300 MB) does not wait for the next run
    }

    [Fact]
    public async Task No_release_no_answer_and_rubbish_mean_no_update()
    {
        Task<AppRelease?> Check(Func<string, HttpResponseMessage> a) => SelfUpdate.CheckAsync(new ServerClient(Http(a)), "3.3.0", _key.Pub, State(), default, _log.Add);
        Assert.Null(await Check(_ => new(HttpStatusCode.NotFound)));
        Assert.Null(await Check(_ => throw new HttpRequestException("down")));
        Assert.Null(await Check(_ => new(HttpStatusCode.OK) { Content = new StringContent("<html>") }));
    }

    [Fact]
    public async Task Tampered_zip_fails_sha_and_keeps_the_old_version()
    {
        var before = Snapshot();
        var good = ReleaseZip("3.4.0");
        var bad = (byte[])good.Clone(); bad[100] ^= 1;
        await Assert.ThrowsAsync<PackageCorruptException>(() => Stage(Rel("3.4.0", good), bad));
        Assert.False(Directory.Exists(Path.Combine(Root, "3.4.0")));   // refused before anything was unpacked
        Assert.Null(SelfUpdate.FindPending(Host));
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task A_size_other_than_the_signed_one_is_refused_before_unpacking()
    {
        var zip = ReleaseZip("3.4.0");
        await Assert.ThrowsAsync<PackageCorruptException>(() => Stage(Rel("3.4.0", zip) with { Size = zip.Length - 1 }, zip));
        Assert.False(Directory.Exists(Path.Combine(Root, "3.4.0")));
    }

    [Fact]
    public async Task A_zip_with_a_path_traversal_entry_is_refused()
    {
        var zip = Zip(("SecureInstaller/SecureInstaller.exe", "3.4.0"), ("../../thoat.txt", "x"));
        await Assert.ThrowsAnyAsync<Exception>(() => Stage(Rel("3.4.0", zip), zip));
        Assert.False(File.Exists(Path.Combine(_tmp, "thoat.txt")));
        Assert.Null(SelfUpdate.FindPending(Host));
        Assert.False(Directory.Exists(Path.Combine(Root, "3.4.0")));
    }

    [Fact]
    public async Task A_zip_whose_program_has_another_version_is_refused()
    {
        var zip = ReleaseZip("3.3.0");                                  // would be offered again after every update
        var ex = await Assert.ThrowsAsync<UserMessageException>(() => Stage(Rel("3.4.0", zip), zip));
        Assert.Equal(string.Format(Strings.UpdateWrongVersion, "3.4.0"), ex.Message);
        Assert.Null(SelfUpdate.FindPending(Host));
    }

    [Theory]
    [InlineData("SecureInstaller/")]
    [InlineData("")]
    public async Task Staged_release_is_applied_from_the_allow_list_only_and_the_new_program_starts(string top)
    {
        var staged = await Staged(top: top);
        Assert.Equal(Path.Combine(Root, "3.4.0"), staged);
        Assert.Empty(Directory.GetFiles(Root));                         // the zip is gone
        Assert.Equal(("3.4.0", 0), (SelfUpdate.FindPending(Host)!.Version, SelfUpdate.FindPending(Host)!.Attempts));

        Assert.Equal(0, Run(staged));
        var s = Snapshot();
        Assert.Equal("3.4.0", s[Exe]);
        Assert.All(Dlls, d => Assert.Equal("new dll", s[Path.Combine(Install, d)]));
        Assert.Equal(Mine, s[Path.Combine(Install, "server.json")]);
        Assert.Equal("bcu", s[Path.Combine(Install, "tools", "BCU", "BCU-console.exe")]);
        Assert.Equal("packager", s[Path.Combine(Install, "tools", "SecureInstaller.Packager.exe")]);
        Assert.DoesNotContain(s.Keys, f => f.EndsWith("random.dll") || f.Contains("DuLieu") || f.EndsWith(".xlsx") || f.Contains("Script-mau") || f.EndsWith(".new") || f.EndsWith("pending"));
        Assert.Null(SelfUpdate.FindPending(Host));
        var p = Assert.Single(_started);
        Assert.Equal((Exe, 0), (p.FileName, p.ArgumentList.Count));
    }

    [Fact]
    public async Task Apply_interrupted_between_files_is_finished_on_the_next_start_and_keeps_BCU_and_server_json()
    {
        var staged = await Staged();
        // power cut: one DLL already replaced, the rest still waiting as .new, the exe not moved
        Put(Install, Dlls[0], "new dll");
        Put(Install, Dlls[1] + ".new", "new dll");
        Put(Install, "SecureInstaller.exe.new", "half");

        var p = SelfUpdate.FindPending(Host);
        Assert.Equal((staged, "3.4.0"), (p!.Dir, p.Version));
        Assert.True(File.Exists(Path.Combine(Install, "SecureInstaller.exe.new")));   // nothing is cleaned while an update is pending
        Assert.Equal(0, Run(staged));

        var s = Snapshot();
        Assert.Equal("3.4.0", s[Exe]);
        Assert.All(Dlls, d => Assert.Equal("new dll", s[Path.Combine(Install, d)]));
        Assert.Equal(Mine, s[Path.Combine(Install, "server.json")]);
        Assert.Equal("bcu", s[Path.Combine(Install, "tools", "BCU", "BCU-console.exe")]);
        Assert.DoesNotContain(s.Keys, f => f.EndsWith(".new"));
        Assert.Null(SelfUpdate.FindPending(Host));
    }

    [Fact]
    public void Leftovers_without_a_marker_are_deleted()
    {
        Put(Install, "SecureInstaller.exe.new", "half");
        Put(Path.Combine(Root, "3.4.0"), "SecureInstaller.exe", "3.4.0");   // unpacked, never confirmed by a marker
        Assert.Null(SelfUpdate.FindPending(Host));
        Assert.False(File.Exists(Path.Combine(Install, "SecureInstaller.exe.new")));
        Assert.False(Directory.Exists(Path.Combine(Root, "3.4.0")));
    }

    [Theory]
    [InlineData("3.4.0")]
    [InlineData("3.5.0")]
    public async Task A_staged_version_not_newer_than_the_installed_one_is_not_applied_and_the_marker_goes(string installed)
    {
        var staged = await Staged();
        Put(Install, "SecureInstaller.exe", installed);                 // upgraded from a USB copy meanwhile
        var before = Snapshot();

        Assert.Equal(0, Run(staged));                                   // the apply process itself
        Assert.Equal(before, Snapshot());
        Assert.False(Directory.Exists(staged));
        Assert.Equal(Exe, Assert.Single(_started).FileName);

        Assert.Equal(staged, await Staged());                           // a power cut left it: the next start of the installed program
        Put(Root, "x.done", "a zip a power cut left behind");
        Assert.Null(SelfUpdate.FindPending(Host));
        Assert.False(Directory.Exists(staged));
        Assert.Empty(Directory.GetFiles(Root));
    }

    [Fact]
    public async Task Arguments_outside_the_update_folder_or_the_install_folder_are_refused()
    {
        var staged = await Staged();
        var before = Snapshot();
        var outside = Path.Combine(_tmp, "noi-khac", "3.4.0");
        Put(outside, "SecureInstaller.exe", "3.4.0"); File.Copy(Path.Combine(staged, "pending"), Path.Combine(outside, "pending"));
        var other = Path.Combine(_tmp, "Windows"); Directory.CreateDirectory(other);

        Assert.NotEqual(0, Run(outside));
        Assert.NotEqual(0, Run(Path.Combine(Root, "..", "noi-khac", "3.4.0")));
        Assert.NotEqual(0, Run(Root));
        Assert.NotEqual(0, Run(staged, install: other));
        Assert.NotEqual(0, Run(staged, self: Path.Combine(outside, "SecureInstaller.exe")));   // not the staged exe itself
        Assert.NotEqual(0, Run(staged, pid: "abc"));
        Assert.NotEqual(0, SelfUpdate.RunApply(new[] { SelfUpdate.ApplyArg }, Exe, Host));
        Assert.Empty(Directory.GetFileSystemEntries(other));
        Assert.Equal(before, Snapshot());
        Assert.Empty(_started);

        File.Delete(Path.Combine(staged, "pending"));                   // no marker: nothing was asked for
        Assert.NotEqual(0, Run(staged));
        Assert.Equal(before, Snapshot());
    }

    [Theory]
    [InlineData("stuck")]
    [InlineData("others")]
    [InlineData("locked")]
    public async Task When_the_program_is_still_in_use_nothing_changes_and_the_old_one_starts_with_the_failure_flag(string why)
    {
        var staged = await Staged();
        var before = Snapshot();
        _oldExits = why != "stuck"; _others = why == "others";
        // a DLL late in the list is in use: not even the files before it may change
        using (why == "locked" ? new FileStream(Path.Combine(Install, Dlls[4]), FileMode.Open, FileAccess.Read, FileShare.Read) : null)
            Assert.NotEqual(0, Run(staged));
        Assert.Equal(before, Snapshot());
        var p = Assert.Single(_started);
        Assert.Equal((Exe, SelfUpdate.FailedArg), (p.FileName, Assert.Single(p.ArgumentList)));
        Assert.NotNull(SelfUpdate.FindPending(Host));                   // the marker stays: the next start tries again
        Assert.NotEmpty(_log);
    }

    [Fact]
    public async Task Each_start_of_the_staged_exe_is_counted_in_the_marker()
    {
        var staged = await Staged();
        SelfUpdate.StartApply(SelfUpdate.FindPending(Host)!, Host);
        SelfUpdate.StartApply(SelfUpdate.FindPending(Host)!, Host);
        Assert.Equal(2, SelfUpdate.FindPending(Host)!.Attempts);
        var p = _started[0];
        Assert.Equal(Path.Combine(staged, "SecureInstaller", "SecureInstaller.exe"), p.FileName);
        Assert.Equal(new[] { SelfUpdate.ApplyArg, staged, Install, Environment.ProcessId.ToString() }, p.ArgumentList);
    }

    [Fact]
    public async Task A_release_without_the_native_dlls_keeps_the_installed_ones_but_is_refused_when_they_are_missing_too()
    {
        var zip = Zip(("SecureInstaller.exe", "3.4.0"));
        File.Delete(Path.Combine(Install, Dlls[2]));
        await Assert.ThrowsAnyAsync<IOException>(() => Stage(Rel("3.4.0", zip), zip));
        Assert.Null(SelfUpdate.FindPending(Host));
        Put(Install, Dlls[2], "old dll");
        var staged = await Stage(Rel("3.4.0", zip), zip);
        Assert.Equal("old dll", File.ReadAllText(Path.Combine(staged, Dlls[2])));   // the staged exe can open by itself
        Assert.Equal(0, Run(staged));
        Assert.Equal("3.4.0", File.ReadAllText(Exe));
    }

    [Theory]
    [InlineData("SecureInstaller/wpfgfx_cor3.dll", "\0\0\0\0\0\0\0")]      // the right size, never written to the disk
    [InlineData("SecureInstaller/SecureInstaller.exe", "")]
    [InlineData("SecureInstaller/PenImc_cor3.dll", null)]
    public async Task Staged_files_damaged_by_a_power_cut_are_thrown_away_and_never_applied(string file, string? content)
    {
        var staged = await Staged();
        var before = Snapshot();
        if (content is null) File.Delete(Path.Combine(staged, file)); else File.WriteAllText(Path.Combine(staged, file), content);
        Assert.NotEqual(0, Run(staged));
        Assert.Equal(before, Snapshot());

        staged = await Staged();                                        // and the next start of the installed program
        if (content is null) File.Delete(Path.Combine(staged, file)); else File.WriteAllText(Path.Combine(staged, file), content);
        Assert.Null(SelfUpdate.FindPending(Host));
        Assert.False(Directory.Exists(staged));
    }

    static bool Replacing(string staged)
    {
        using var d = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(staged, "pending")));
        return d.RootElement.TryGetProperty("replacing", out var r) && r.GetBoolean();
    }

    [Fact]
    public async Task A_replace_cut_during_the_second_attempt_is_resumed_before_the_window_and_completed()
    {
        var staged = await Staged();
        SelfUpdate.StartApply(SelfUpdate.FindPending(Host)!, Host);
        SelfUpdate.StartApply(SelfUpdate.FindPending(Host)!, Host);
        // the second DLL cannot be moved into place: the first one is new by then, the exe still old
        File.Delete(Path.Combine(Install, Dlls[1]));
        Directory.CreateDirectory(Path.Combine(Install, Dlls[1]));
        Assert.NotEqual(0, Run(staged));
        Assert.Equal(("new dll", "3.3.0"), (File.ReadAllText(Path.Combine(Install, Dlls[0])), File.ReadAllText(Exe)));
        Assert.True(Replacing(staged));
        Directory.Delete(Path.Combine(Install, Dlls[1]));
        _started.Clear(); _checked.Clear();

        Assert.False(SelfUpdate.ResumeBeforeWindow(_tmp, Array.Empty<string>(), Host));      // not the installed copy
        Assert.False(SelfUpdate.ResumeBeforeWindow(Install, new[] { SelfUpdate.FailedArg }, Host));
        Assert.False(SelfUpdate.ResumeBeforeWindow(Install, Array.Empty<string>(), Host with { UpdaterRuns = () => true }));
        _others = true;
        Assert.False(SelfUpdate.ResumeBeforeWindow(Install, Array.Empty<string>(), Host));
        _others = false;
        Assert.Empty(_started);

        Assert.True(SelfUpdate.ResumeBeforeWindow(Install, Array.Empty<string>(), Host));
        Assert.Equal(new[] { SelfUpdate.ApplyArg, staged }, Assert.Single(_started).ArgumentList.Take(2));
        _selfCheck = null;                                              // a slow machine must not block the healing: it passed already
        Assert.Equal(0, Run(staged));
        Assert.Empty(_checked);
        Assert.Equal("3.4.0", File.ReadAllText(Exe));
        Assert.All(Dlls, d => Assert.Equal("new dll", File.ReadAllText(Path.Combine(Install, d))));
        Assert.Null(SelfUpdate.FindPending(Host));
    }

    [Fact]
    public async Task A_failed_attempt_that_moved_nothing_is_not_resumed_without_a_window()
    {
        var staged = await Staged();
        SelfUpdate.StartApply(SelfUpdate.FindPending(Host)!, Host);
        _selfCheck = 1;
        Assert.NotEqual(0, Run(staged));
        _selfCheck = 0;
        var asked = 0;
        Assert.NotEqual(0, SelfUpdate.RunApply(new[] { SelfUpdate.ApplyArg, staged, Install, "77" },
            Path.Combine(SelfUpdate.ProgramDir(staged), "SecureInstaller.exe"), Host with { OtherInstance = () => ++asked > 1 }));
        Assert.False(Replacing(staged));
        _started.Clear();
        Assert.False(SelfUpdate.ResumeBeforeWindow(Install, Array.Empty<string>(), Host));
        Assert.Empty(_started);
    }

    [Fact]
    public async Task A_power_cut_while_counting_an_attempt_does_not_make_the_staging_look_damaged()
    {
        var staged = await Staged();
        Put(staged, "pending.new", "half");
        Assert.NotNull(SelfUpdate.FindPending(Host));
        Assert.Equal(0, Run(staged));
        Assert.Equal("3.4.0", File.ReadAllText(Exe));
    }

    [Fact]
    public async Task A_window_opened_while_the_new_files_were_copied_stops_the_replace_before_the_first_move()
    {
        var staged = await Staged();
        var asked = 0;
        var host = Host with { OtherInstance = () => ++asked > 1 };     // nobody at first, then a second click
        Assert.NotEqual(0, SelfUpdate.RunApply(new[] { SelfUpdate.ApplyArg, staged, Install, "77" }, Path.Combine(SelfUpdate.ProgramDir(staged), "SecureInstaller.exe"), host));
        Assert.Equal("3.3.0", File.ReadAllText(Exe));
        Assert.All(Dlls, d => Assert.Equal("old dll", File.ReadAllText(Path.Combine(Install, d))));
        Assert.Empty(Directory.GetFiles(Install, "*.new", SearchOption.AllDirectories));
        Assert.NotNull(SelfUpdate.FindPending(Host));
    }

    [Fact]
    public void A_process_whose_path_cannot_be_read_is_not_ours()
    {
        // any account can start a program named SecureInstaller that nobody may open
        Assert.False(UpdateHost.AnyPath(new[] { 1, 2 }, id => id == 1 ? null : @"D:\x.exe", f => f == Exe));
        Assert.True(UpdateHost.AnyPath(new[] { 1, 2 }, id => id == 1 ? null : Exe, f => f == Exe));
        Assert.Equal(Environment.ProcessPath, UpdateHost.ImagePath(Environment.ProcessId), ignoreCase: true);   // the kernel's answer for a real process
        Assert.Null(UpdateHost.ImagePath(0));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(null)]   // no answer in 60 s
    public async Task A_new_program_that_fails_its_self_check_replaces_nothing(int? code)
    {
        var staged = await Staged();
        var before = Snapshot();
        _selfCheck = code;
        Assert.NotEqual(0, Run(staged));
        Assert.Equal(before, Snapshot());
        var p = Assert.Single(_checked);
        Assert.Equal((Path.Combine(SelfUpdate.ProgramDir(staged), "SecureInstaller.exe"), SelfUpdate.SelfCheckArg), (p.FileName, Assert.Single(p.ArgumentList)));
        Assert.Equal("1", p.Environment["DOTNET_DISABLE_GUI_ERRORS"]);  // no error box nobody answers
        Assert.Equal(SelfUpdate.FailedArg, Assert.Single(Assert.Single(_started).ArgumentList));
        Assert.NotNull(SelfUpdate.FindPending(Host));

        _selfCheck = 0;
        Assert.Equal(0, Run(staged));
        Assert.Equal("3.4.0", File.ReadAllText(Exe));
    }

    [Fact]
    public async Task An_open_guide_is_skipped_and_logged_the_program_still_updates()
    {
        Put(Install, "HUONG-DAN-SU-DUNG.txt", "old guide");
        var staged = await Staged();
        using (new FileStream(Path.Combine(Install, "HUONG-DAN-SU-DUNG.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Equal(0, Run(staged));
        Assert.Equal("3.4.0", File.ReadAllText(Exe));
        Assert.Equal("old guide", File.ReadAllText(Path.Combine(Install, "HUONG-DAN-SU-DUNG.txt")));
        Assert.Contains("HUONG-DAN-SU-DUNG.txt", Assert.Single(_log).Message);
        Assert.Empty(Directory.GetFiles(Install, "*.new", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task An_update_staged_for_another_server_is_thrown_away()
    {
        var staged = await Staged();
        Put(Install, "server.json", ConfigJson(CatalogSigner.NewKeyPair().Item2));
        Assert.NotEqual(0, Run(staged));
        Assert.Equal("3.3.0", File.ReadAllText(Exe));
        Assert.Null(SelfUpdate.FindPending(Host));
        Assert.False(Directory.Exists(staged));
    }

    [Fact]
    public async Task A_refused_zip_is_remembered_but_a_dropped_network_is_not()
    {
        var good = ReleaseZip("3.4.0");
        var bad = (byte[])good.Clone(); bad[100] ^= 1;
        var r = Rel("3.4.0", good);
        Assert.Null(SelfUpdate.WhyRefused(r, Host));
        Assert.Equal(Strings.ServerUnreachable, (await Assert.ThrowsAsync<ServerUnreachableException>(() =>
            SelfUpdate.StageAsync(Http(_ => throw new IOException("dropped")), r, Host, null, default, _ => TimeSpan.Zero))).Message);
        Assert.Null(SelfUpdate.WhyRefused(r, Host));

        await Assert.ThrowsAsync<PackageCorruptException>(() => Stage(r, bad));
        Assert.Equal(Strings.UpdateBadPackage, SelfUpdate.WhyRefused(r, Host));
        Assert.Null(SelfUpdate.WhyRefused(Rel("3.4.1", bad), Host));
        await Stage(r, good);
        Assert.Null(SelfUpdate.WhyRefused(r, Host));
    }

    [Fact]
    public async Task A_partial_download_damaged_by_a_power_cut_does_not_condemn_a_good_zip()
    {
        var zip = ReleaseZip("3.4.0");
        var r = Rel("3.4.0", zip);
        Directory.CreateDirectory(Root);
        File.WriteAllBytes(Path.Combine(Root, r.Sha256 + ".part"), new byte[zip.Length]);   // full length, all zeros
        await Stage(r, zip);
        Assert.NotNull(SelfUpdate.FindPending(Host));
    }
}
