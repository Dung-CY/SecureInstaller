using Installer.Core.Install;
using Installer.Core.Model;

namespace Installer.Core.Tests.Install;

public class ExeInstallerTests : IDisposable
{
    private readonly string _top = Path.Combine(Path.GetTempPath(), "SI_t_" + Guid.NewGuid().ToString("N"));
    private readonly string _root;

    public ExeInstallerTests()
    {
        _root = Path.Combine(_top, "Dự án 1", "setup x");
        Directory.CreateDirectory(_root);
    }

    public void Dispose() { try { Directory.Delete(_top, true); } catch { } }

    private sealed class Collect : IProgress<InstallProgress>
    {
        public List<InstallProgress> Items = new();
        public void Report(InstallProgress v) => Items.Add(v);
    }

    private string Script(string name, string body)
    {
        var p = Path.Combine(_root, name);
        File.WriteAllText(p, "@echo off\r\n" + body + "\r\n");
        return p;
    }

    [Fact]
    public async Task Exe_passes_args_with_vietnamese_path()
    {
        var src = Path.Combine(AppContext.BaseDirectory, "TestData", "fake-setup.cmd");
        var dst = Path.Combine(_root, "fake-setup.cmd");
        File.Copy(src, dst);
        var prog = new Collect();
        var o = await new ExeInstaller().RunAsync(
            new InstallRequest(InstallerType.Exe, dst, "/S /D=C:\\X", null, TimeSpan.FromSeconds(20)), prog, CancellationToken.None);
        Assert.Equal(InstallStatus.Success, o.Status);
        Assert.Equal("/S /D=C:\\X", File.ReadAllText(Path.Combine(_root, "out.txt")).Trim());
        Assert.Equal(new InstallProgress(100, "Hoàn tất"), prog.Items[^1]);
        Assert.Equal("Đang khởi động bộ cài", prog.Items[0].Step);
    }

    [Fact]
    public async Task Exe_nonzero_exit_maps_failed()
    {
        var s = Script("exit1603.cmd", "exit /b 1603");
        var o = await new ExeInstaller().RunAsync(
            new InstallRequest(InstallerType.Exe, s, "", null, TimeSpan.FromSeconds(20)), new Collect(), CancellationToken.None);
        Assert.Equal(InstallStatus.Failed, o.Status);
        Assert.Equal(1603, o.ExitCode);
        Assert.Equal("Lỗi cài đặt (mã 1603)", o.Message);
    }

    [Fact]
    public async Task An_installer_that_never_exits_is_done_once_the_package_shows_up_plus_the_grace()
    {
        // e.g. a dialog left open, or the installer that turns into the running app: it never exits by itself.
        var s = Script("never.cmd", "ping -n 60 127.0.0.1 >nul");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var installedAfter = TimeSpan.FromSeconds(1);
        var o = await new ExeInstaller { Poll = TimeSpan.FromMilliseconds(200), InstalledGrace = TimeSpan.FromSeconds(1) }.RunAsync(
            new InstallRequest(InstallerType.Exe, s, "", null, TimeSpan.FromSeconds(50), () => sw.Elapsed > installedAfter),
            new Collect(), CancellationToken.None);
        Assert.Equal((InstallStatus.Success, ExeInstaller.StillRunning), (o.Status, o.Message));
        Assert.InRange(sw.Elapsed, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10));   // waited the grace, not the 60 s
    }

    [Fact]
    public async Task Not_seen_on_the_machine_still_times_out()
    {
        var s = Script("never2.cmd", "ping -n 30 127.0.0.1 >nul");
        var o = await new ExeInstaller { Poll = TimeSpan.FromMilliseconds(200) }.RunAsync(
            new InstallRequest(InstallerType.Exe, s, "", null, TimeSpan.FromSeconds(1), () => false), new Collect(), CancellationToken.None);
        Assert.Equal(InstallStatus.Timeout, o.Status);
    }

    [Fact]
    public async Task Exe_timeout_kills_and_returns_Timeout()
    {
        var s = Script("sleep.cmd", "ping -n 30 127.0.0.1 >nul");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var o = await new ExeInstaller().RunAsync(
            new InstallRequest(InstallerType.Exe, s, "", null, TimeSpan.FromSeconds(1)), new Collect(), CancellationToken.None);
        Assert.Equal(InstallStatus.Timeout, o.Status);
        Assert.Equal("Quá thời gian cài đặt", o.Message);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), sw.Elapsed.ToString());
    }

    [Fact]
    public async Task Exe_cancel_kills_and_returns_Failed()
    {
        var s = Script("sleep.cmd", "ping -n 30 127.0.0.1 >nul");
        using var cts = new CancellationTokenSource(500);
        var o = await new ExeInstaller().RunAsync(
            new InstallRequest(InstallerType.Exe, s, "", null, TimeSpan.FromSeconds(20)), new Collect(), cts.Token);
        Assert.Equal(InstallStatus.Failed, o.Status);
        Assert.Equal("Người dùng hủy cài đặt", o.Message);
    }

    [Fact]
    public async Task A_bootstrapper_that_returns_at_once_is_waited_for_until_its_child_finishes()
    {
        // Like setup.exe bootstrappers: hand the work to a child process and exit 0 straight away. The workspace is
        // deleted right after RunAsync returns, so returning before the child is done would break the install.
        var s = Script("boot.cmd", "start \"\" /b cmd /c \"ping -n 3 127.0.0.1 >nul & echo xong>\"%~dp0done.txt\"\"\r\nexit /b 0");
        var o = await new ExeInstaller().RunAsync(
            new InstallRequest(InstallerType.Exe, s, "", null, TimeSpan.FromSeconds(30)), new Collect(), CancellationToken.None);
        Assert.Equal(InstallStatus.Success, o.Status);
        Assert.True(File.Exists(Path.Combine(_root, "done.txt")));
    }

    [Fact]
    public async Task A_child_left_running_does_not_hold_the_install_past_the_tail_wait()
    {
        var s = Script("launch.cmd", "start \"\" /b ping -n 30 127.0.0.1 >nul" + Environment.NewLine + "exit /b 0");   // e.g. the app started at the end
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var o = await new ExeInstaller { TailWait = TimeSpan.FromSeconds(2) }.RunAsync(
            new InstallRequest(InstallerType.Exe, s, "", null, TimeSpan.FromSeconds(60)), new Collect(), CancellationToken.None);
        Assert.Equal(InstallStatus.Success, o.Status);
        Assert.InRange(sw.Elapsed.TotalSeconds, 1.5, 15);
    }

    [Fact]
    public async Task Exe_missing_file_fails()
    {
        var o = await new ExeInstaller().RunAsync(
            new InstallRequest(InstallerType.Exe, Path.Combine(_root, "nope.exe"), "", null, TimeSpan.FromSeconds(5)), new Collect(), CancellationToken.None);
        Assert.Equal(InstallStatus.Failed, o.Status);
    }

    [Fact]
    public void Factory_returns_runners()
    {
        var f = new InstallerRunnerFactory();
        Assert.IsType<MsiInstaller>(f.For(InstallerType.Msi));
        Assert.IsType<ExeInstaller>(f.For(InstallerType.Exe));
        Assert.IsType<ZipInstaller>(f.For(InstallerType.Zip));
    }
}
