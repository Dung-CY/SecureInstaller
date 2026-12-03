using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Installer.App.ViewModels;
using Installer.Core;
using Installer.Core.Crypto;
using Installer.Core.Model;
using Installer.Core.Platform;
using Installer.Core.Server;
using Installer.Core.Vault;

namespace Installer.App.Tests;

/// <summary>Every folder is under the temp folder and nothing is started: the exe's text is its version.</summary>
public class StartupViewModelTests : IDisposable
{
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "SI_start_" + Guid.NewGuid().ToString("N"), "Dự án 1");
    string Install => Path.Combine(_tmp, "Program Files", "SecureInstaller");
    string Root => Path.Combine(_tmp, "update");
    readonly (byte[] Priv, byte[] Pub) _key = CatalogSigner.NewKeyPair();
    readonly List<ProcessStartInfo> _started = new();
    readonly Server _server = new();
    int _connects, _exits, _logins;
    bool _others, _down;
    ManualResetEventSlim? _connectGate;

    sealed class Server : HttpMessageHandler
    {
        public SignedJson? Latest;
        public byte[] Zip = Array.Empty<byte>();
        public int Asked, Downloads;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var path = r.RequestUri!.AbsolutePath;
            if (path == "/api/app/latest") Asked++; else Downloads++;
            return Task.FromResult<HttpResponseMessage>(path == "/api/app/latest"
                ? Latest is null ? new(HttpStatusCode.NotFound) : new(HttpStatusCode.OK) { Content = JsonContent.Create(Latest) }
                : new(HttpStatusCode.OK) { Content = new ByteArrayContent(Zip) });
        }
    }

    public StartupViewModelTests()
    {
        Program(Install, "3.3.0");
        Config(Install);
    }

    public void Dispose() { try { Directory.Delete(Path.GetDirectoryName(_tmp)!, true); } catch { } }

    static void Program(string dir, string version)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "SecureInstaller.exe"), version);
        foreach (var d in new[] { "D3DCompiler_47_cor3.dll", "PenImc_cor3.dll", "PresentationNative_cor3.dll", "vcruntime140_cor3.dll", "wpfgfx_cor3.dll" })
            File.WriteAllText(Path.Combine(dir, d), "dll");
    }

    void Config(string dir) => File.WriteAllText(Path.Combine(dir, ServerConfig.FileName), System.Text.Json.JsonSerializer.Serialize(
        new ServerConfig(new() { "127.0.0.1" }, 8443, Convert.ToBase64String(new byte[32]), Guid.NewGuid(), Convert.ToBase64String(_key.Pub)), Json.Options));

    void Publish(string version, string? programVersion = null)
    {
        var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
        using (var w = new StreamWriter(z.CreateEntry("SecureInstaller/SecureInstaller.exe").Open())) w.Write(programVersion ?? version);
        _server.Zip = ms.ToArray();
        var (json, sig) = AppRelease.Sign(new(version, Convert.ToHexString(SHA256.HashData(_server.Zip)).ToLowerInvariant(), _server.Zip.Length, DateTimeOffset.UtcNow), _key.Priv);
        _server.Latest = new(json, sig);
    }

    StartupViewModel? New(string? exeDir = null, params string[] args) => StartupViewModel.For(exeDir ?? Install, args,
        new UpdateHost(Install, Root, _started.Add, () => _others, (_, _) => true)
        {
            Version = f => File.Exists(f) ? File.ReadAllText(f) : null, LockName = "SI.Test." + Guid.NewGuid().ToString("N"), RetryFor = TimeSpan.Zero,
        },
        _ =>
        {
            _connects++;
            _connectGate?.Wait();
            return _down ? throw new ServerUnreachableException(Strings.ServerUnreachable) : new ServerClient(new HttpClient(_server) { BaseAddress = new Uri("https://may-chu/") });
        },
        () => _exits++, c => { _logins++; _connect = c; }, Path.Combine(_tmp, "state"), TimeSpan.FromSeconds(_connectGate is null ? 10 : 0.2),
        Path.Combine(_tmp, "Desktop"), Path.Combine(_tmp, "Start"));

    Func<ServerConfig, ServerClient>? _connect;

    [Fact]
    public void Folder_mode_never_shows_the_card_or_asks_the_server()
    {
        var folder = Path.Combine(_tmp, "USB");
        Program(folder, "3.3.0");
        Assert.Null(New(folder));
        File.WriteAllText(Path.Combine(folder, ServerConfig.FileName), "{ hỏng");
        Assert.Null(New(folder));                                       // the login screen tells about a broken file, as before
        Assert.Equal((0, 0), (_connects, _server.Asked));
    }

    [Fact]
    public async Task First_run_installs_behind_the_card_and_hands_over_with_its_arguments()
    {
        Directory.Delete(Install, true);
        var usb = Path.Combine(_tmp, "USB");
        Program(usb, "3.3.0"); Config(usb);
        var vm = New(usb, "x")!;
        var run = vm.RunAsync();
        Assert.Equal(Strings.Installing, vm.Title);
        Assert.Equal(Strings.InstallingNote, vm.Note);
        await run;
        Assert.Equal("3.3.0", File.ReadAllText(Path.Combine(Install, "SecureInstaller.exe")));
        var p = Assert.Single(_started);
        Assert.Equal((Path.Combine(Install, "SecureInstaller.exe"), "x"), (p.FileName, Assert.Single(p.ArgumentList)));
        Assert.Equal((1, 0, 0), (_exits, _logins, _connects));
    }

    [Fact]
    public async Task A_failed_install_is_told_and_the_program_can_run_from_its_folder()
    {
        Directory.Delete(Install, true);
        File.WriteAllText(Install, "a file where the folder should be");
        var usb = Path.Combine(_tmp, "USB");
        Program(usb, "3.3.0"); Config(usb);
        var vm = New(usb)!;
        await vm.RunAsync();
        Assert.True(vm.IsFailed);
        Assert.Equal("Không cài được SecureInstaller vào máy", vm.Title);
        Assert.Equal((0, 0), (_exits, _logins));
        vm.UseCurrentCommand.Execute(null);
        Assert.Equal((0, 1, 0), (_exits, _logins, _server.Asked));
    }

    [Fact]
    public async Task Nothing_newer_goes_on_to_the_login_with_the_connection_already_made()
    {
        Publish("3.3.0");
        await New()!.RunAsync();
        Assert.Equal((1, 1, 0, 0), (_logins, _server.Asked, _server.Downloads, _started.Count));
        _connect!(null!).Dispose();
        Assert.Equal(1, _connects);                                     // the login does not connect again
        _connect(null!).Dispose();
        Assert.Equal(2, _connects);                                     // "Thử lại" later does
    }

    [Fact]
    public async Task An_unreachable_server_is_tried_once_for_the_update_and_the_login_together()
    {
        _down = true;
        await New()!.RunAsync();
        Assert.Equal((1, 1), (_logins, _connects));
        Assert.Throws<ServerUnreachableException>(() => _connect!(null!));
        Assert.Equal(1, _connects);

        // a server that takes too long: the login opens and waits for the same attempt
        _down = false; _connects = _logins = 0; _connectGate = new(false);
        Publish("3.4.0");
        await New()!.RunAsync();
        Assert.Equal((1, 0), (_logins, _server.Asked));
        _connectGate.Set();
        _connect!(null!).Dispose();
        Assert.Equal(1, _connects);
    }

    [Fact]
    public async Task A_newer_release_is_downloaded_and_the_staged_exe_takes_over()
    {
        Publish("3.4.0");
        var titles = new List<string>();
        var vm = New()!;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.Title)) titles.Add(vm.Title); };
        await vm.RunAsync();
        Assert.Contains(string.Format(Strings.Updating, "3.4.0"), titles);
        Assert.Equal((1, 0), (_exits, _logins));
        Assert.Equal(new[] { SelfUpdate.ApplyArg, Path.Combine(Root, "3.4.0"), Install, Environment.ProcessId.ToString() }, Assert.Single(_started).ArgumentList);
        Assert.Equal("3.3.0", File.ReadAllText(Path.Combine(Install, "SecureInstaller.exe")));   // only the staged exe replaces files
    }

    [Fact]
    public async Task Startup_failure_offers_continue_with_current_version()
    {
        Publish("3.4.0");
        _server.Zip[60] ^= 1;                                           // replaced on the server's disk
        var vm = New()!;
        await vm.RunAsync();
        Assert.True(vm.IsFailed);
        Assert.Equal(string.Format(Strings.UpdateFailed, Strings.UpdateBadPackage), vm.Title + ": " + vm.Note);
        Assert.Equal((0, 0, 0), (_exits, _logins, _started.Count));

        await vm.RetryCommand.ExecuteAsync(null);                       // still bad
        Assert.True(vm.IsFailed);
        vm.UseCurrentCommand.Execute(null);
        Assert.Equal((0, 1), (_exits, _logins));
        Assert.Equal("3.3.0", File.ReadAllText(Path.Combine(Install, "SecureInstaller.exe")));
    }

    [Fact]
    public async Task A_repeated_failure_does_not_loop()
    {
        Publish("3.4.0");
        await New()!.RunAsync();                                        // start 1: staged and handed over, but the staged exe never replaced anything
        await New()!.RunAsync();                                        // start 2: tries again without asking the server
        Assert.Equal((2, 2, 1, 1), (_started.Count, _exits, _server.Asked, _server.Downloads));

        for (var start = 3; start < 6; start++)
        {
            var vm = New()!;
            await vm.RunAsync();
            Assert.True(vm.IsFailed);
            Assert.Equal((2, 2), (_started.Count, _exits));
            vm.UseCurrentCommand.Execute(null);
        }
        Assert.Equal((3, 1), (_logins, _server.Downloads));

        var again = New()!;
        await again.RunAsync();
        await again.RetryCommand.ExecuteAsync(null);                    // only the user starts it again
        Assert.Equal(3, _started.Count);

        Publish("3.4.1");                                               // a repaired release gets in by itself
        await New()!.RunAsync();
        Assert.Contains(Path.Combine(Root, "3.4.1"), _started[3].ArgumentList);
    }

    [Fact]
    public async Task After_a_failed_apply_the_old_program_shows_the_card_at_once_and_the_next_start_tries_again()
    {
        Publish("3.4.0");
        await New()!.RunAsync();
        var vm = New(null, SelfUpdate.FailedArg)!;                      // started by the apply process
        _others = true;                                                 // also when another window was the reason
        await vm.RunAsync();
        Assert.True(vm.IsFailed);
        Assert.StartsWith(Strings.UpdateNotApplied, vm.Note);
        await vm.RetryCommand.ExecuteAsync(null);
        Assert.True(vm.IsFailed);
        Assert.Single(_started);
        _others = false;
        await New()!.RunAsync();
        Assert.Equal(2, _started.Count);
    }

    [Fact]
    public async Task While_another_window_of_the_program_is_open_the_update_waits_for_a_later_start()
    {
        Publish("3.4.0");
        _others = true;
        await New()!.RunAsync();
        Assert.Equal((1, 0, 0), (_logins, _server.Asked, _started.Count));
    }
}
