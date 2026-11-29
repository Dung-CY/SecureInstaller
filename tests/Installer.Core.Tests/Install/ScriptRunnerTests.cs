using System.Text;
using Installer.Core.Install;
using Installer.Core.Model;

namespace Installer.Core.Tests.Install;

public class ScriptRunnerTests : IDisposable
{
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "SI_test_" + Guid.NewGuid().ToString("N"), "Thư mục có dấu");

    public ScriptRunnerTests() => Directory.CreateDirectory(_tmp);
    public void Dispose() { try { Directory.Delete(Path.GetDirectoryName(_tmp)!, true); } catch { } }

    string Script(string name, string body)
    {
        var p = Path.Combine(_tmp, name);
        File.WriteAllText(p, body, new UTF8Encoding(true));
        return p;
    }

    static Task<InstallOutcome> Run(string path, int timeoutSec = 60, CancellationToken ct = default) =>
        new ScriptRunner().RunAsync(new InstallRequest(InstallerType.Script, path, "", null, TimeSpan.FromSeconds(timeoutSec)),
            new Progress<InstallProgress>(), ct);

    [Fact]
    public async Task A_bom_less_utf8_powershell_script_keeps_vietnamese_text()
    {
        var p = Path.Combine(_tmp, "ten.ps1");
        File.WriteAllText(p, "New-Item -ItemType File -Path (Join-Path $PSScriptRoot 'Phần mềm Kế toán.txt') | Out-Null\r\nexit 0\r\n",
            new UTF8Encoding(false));                       // older packages stored their scripts without a BOM
        var r = await Run(p);
        Assert.Equal(InstallStatus.Success, r.Status);
        Assert.True(File.Exists(Path.Combine(_tmp, "Phần mềm Kế toán.txt")));
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, File.ReadAllBytes(p)[..3]);   // given a BOM: on a non-UTF-8 Windows PowerShell 5.1 reads ANSI
    }

    [Fact]
    public async Task Pause_and_set_p_do_not_wait_for_a_key_nobody_can_press()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = await Run(Script("pause.cmd", "@echo off\r\npause\r\nset /p X=Nhap:\r\necho xong\r\nexit /b 0\r\n"), timeoutSec: 20);
        Assert.Equal(InstallStatus.Success, r.Status);
        Assert.Contains("xong", r.Detail);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task Cmd_exit_0_is_success()
    {
        var r = await Run(Script("ok.cmd", "@echo off\r\nexit /b 0\r\n"));
        Assert.Equal(InstallStatus.Success, r.Status);
    }

    [Fact]
    public async Task Cmd_exit_3_is_failed_with_code()
    {
        var r = await Run(Script("bad.cmd", "@echo off\r\nexit /b 3\r\n"));
        Assert.Equal(InstallStatus.Failed, r.Status);
        Assert.Equal(3, r.ExitCode);
        Assert.Equal("Lỗi cài đặt (mã 3)", r.Message);
    }

    [Fact]
    public async Task Output_is_captured_and_limited_to_4000_chars()
    {
        var r = await Run(Script("out.cmd", "@echo off\r\necho hello-out\r\necho hello-err 1>&2\r\n"));
        Assert.Contains("hello-out", r.Detail);
        Assert.Contains("hello-err", r.Detail);

        var big = await Run(Script("big.cmd", "@echo off\r\nfor /l %%i in (1,1,2000) do echo line-%%i-xxxxxxxxxxxx\r\n"));
        Assert.Equal(InstallStatus.Success, big.Status);
        Assert.True(big.Detail!.Length <= ScriptRunner.MaxOutput);
        Assert.Contains("line-2000-", big.Detail);
    }

    [Fact]
    public async Task Timeout_kills_process_tree()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = await Run(Script("slow.cmd", "@echo off\r\nping -n 30 127.0.0.1 >nul\r\n"), timeoutSec: 1);
        Assert.Equal(InstallStatus.Timeout, r.Status);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"took {sw.Elapsed}");
    }

    [Fact]
    public async Task Background_child_holding_pipes_is_not_a_timeout()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = await Run(Script("bg.cmd", "@echo off\r\nstart \"\" /b ping -n 20 127.0.0.1 >nul\r\nexit 0\r\n"), timeoutSec: 60);
        Assert.Equal(InstallStatus.Success, r.Status);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(12), $"took {sw.Elapsed}");
    }

    [Fact]
    public async Task Script_with_space_and_vietnamese_name_runs_and_output_captured()
    {
        var r = await Run(Script("cấu hình 1.cmd", "@echo off\r\necho hello-viet\r\n"));
        Assert.Equal(InstallStatus.Success, r.Status);
        Assert.Contains("hello-viet", r.Detail);
    }

    [Fact]
    public async Task Ps1_vietnamese_output_decodes_without_throwing()
    {
        // The OEM code page may not represent Vietnamese here, so only the no-throw/success contract is asserted unconditionally.
        var r = await Run(Script("vn.ps1", "[Console]::OutputEncoding = [System.Text.Encoding]::GetEncoding([System.Globalization.CultureInfo]::CurrentCulture.TextInfo.OEMCodePage)\r\nWrite-Output 'xin chào ABC'\r\n"));
        Assert.Equal(InstallStatus.Success, r.Status);
        Assert.Contains("ABC", r.Detail);
    }

    [Fact]
    public async Task Ps1_runs_and_writes_file_in_script_folder()
    {
        var p = Script("w.ps1", "Set-Content -LiteralPath (Join-Path (Get-Location) 'made.txt') -Value 'xin chào'\r\nWrite-Output 'ps-ok'\r\n");
        var r = await Run(p);
        Assert.Equal(InstallStatus.Success, r.Status);
        Assert.True(File.Exists(Path.Combine(_tmp, "made.txt")));
        Assert.Contains("ps-ok", r.Detail);
    }
}
