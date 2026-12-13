using System.Text;
using System.Text.RegularExpressions;
using Installer.Core.Install;
using Installer.Core.Model;

namespace Installer.Core.Tests.Install;

/// <summary>samples/Script-mau/7-cai-kaspersky.ps1 with its "may" region (registry, MSI reading, msiexec) replaced by fakes: nothing is installed.</summary>
public sealed class KasperskyScriptTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "Dự án kas " + Guid.NewGuid().ToString("N")[..8]);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    static string Source([System.Runtime.CompilerServices.CallerFilePath] string me = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(me)!, "..", "..", "..", "samples", "Script-mau", "7-cai-kaspersky.ps1")));

    /// <param name="old">"version code" on the machine, or null; same order as the kit: agent, KES, endpoint agent.</param>
    async Task<(InstallOutcome Outcome, string[] Runs)> Run(string?[] old, string[] kit, int exit = 0, string? mid = null)
    {
        foreach (var f in new[] { "networkagent.msi", @"kes\kes_win.msi", @"kea\endpointagent.msi" }.Concat(mid is null ? [] : [@"kes-trung-gian\kes_win.msi"]))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_dir, f))!);
            File.WriteAllText(Path.Combine(_dir, f), "");
        }
        static string Val(string? s) => s is null ? "$null" : $"@{{ Ban = [version]'{s.Split(' ')[0]}'; Ma = '{s.Split(' ')[1]}' }}";
        var fakes = $$"""
            function Get-DaCai($mau) { if ($mau -like '*Network*') { {{Val(old[0])}} } elseif ($mau -like '*Security*') { {{Val(old[1])}} } else { {{Val(old[2])}} } }
            function Get-BoCai($file) { if ($file -like '*networkagent*') { {{Val(kit[0])}} } elseif ($file -like '*trung-gian*') { {{Val(mid)}} } elseif ($file -like '*kes_win*') { {{Val(kit[1])}} } else { {{Val(kit[2])}} } }
            function Invoke-Msi($thamSo) { Add-Content (Join-Path $PSScriptRoot 'runs.txt') $thamSo; if ($thamSo -match '/l\*v "([^"]+)"') { Set-Content $matches[1] 'dau log', 'Error 1920. Service failed to start', 'Action ended: Return value 3.', 'cuoi log' -Encoding Unicode }; {{exit}} }
            """;
        var src = Source().Replace("$env:ProgramData", "$PSScriptRoot");
        var text = Regex.Replace(src, "#region may.*?#endregion", _ => fakes, RegexOptions.Singleline);
        Assert.NotEqual(src, text);
        var path = Path.Combine(_dir, "cai.ps1");
        File.WriteAllText(path, text, new UTF8Encoding(true));
        var o = await new ScriptRunner().RunAsync(new InstallRequest(InstallerType.Script, path, "", null, TimeSpan.FromSeconds(60)), new Progress<InstallProgress>(), default);
        var runs = Path.Combine(_dir, "runs.txt");
        return (o, File.Exists(runs) ? File.ReadAllLines(runs) : []);
    }

    static readonly string[] Kit = { "15.1.0.20748 {NA}", "12.9.0.384 {KES129}", "3.16.0.1 {KEA}" };

    [Fact]
    public async Task A_clean_machine_gets_agent_and_KES_but_no_endpoint_agent_beside_KES_12_1_and_newer()
    {
        var (o, runs) = await Run(new string?[] { null, null, null }, Kit);
        Assert.Equal(InstallStatus.Success, o.Status);
        Assert.Equal(2, runs.Length);
        Assert.Contains("networkagent.msi\" EULA=1 SERVERADDRESS=192.168.1.10 /qn", runs[0]);
        Assert.Contains("kes_win.msi", runs[1]);
        Assert.All(runs, r => Assert.DoesNotContain("REINSTALL", r));
    }

    [Fact]
    public async Task KES_12_1_is_upgraded_in_place_and_the_restart_is_reported()
    {
        var (o, runs) = await Run(new string?[] { "14.2.0.26967 {NA}", "12.1.0.506 {KES121}", "3.14.0.1 {KEA}" }, Kit, exit: 3010);
        Assert.Equal(InstallStatus.RebootRequired, o.Status);
        Assert.Equal(2, runs.Length);
        Assert.EndsWith("REINSTALL=ALL REINSTALLMODE=vomus", runs[0]);   // same product code: without it Windows answers 1638
        Assert.DoesNotContain("REINSTALL", runs[1]);                     // another product code: the MSI replaces the old one itself
    }

    [Fact]
    public async Task Same_or_newer_is_left_alone_without_an_error()
    {
        var (o, runs) = await Run(new string?[] { "15.1.0.20748 {NA}", "12.10.0.466 {K}", null }, Kit);
        Assert.Equal(InstallStatus.Success, o.Status);
        Assert.Empty(runs);
    }

    [Fact]
    public async Task Too_old_KES_stops_before_anything_is_touched_and_says_why()
    {
        var (o, runs) = await Run(new string?[] { null, "11.6.0.394 {K}", null }, Kit);
        Assert.Equal(InstallStatus.Failed, o.Status);
        Assert.Empty(runs);
        Assert.Contains("KES 11.6.0.394 khong nang cap thang len 12.9.0.384", o.Message);
    }

    [Theory]
    [InlineData("12.12.0.522", null, InstallStatus.Success, "kes\\kes_win.msi")]
    [InlineData("14.1.0.423", null, InstallStatus.Success, "kes\\kes_win.msi")]
    [InlineData("14.2.0.536", null, InstallStatus.Failed, null)]                                     // Kaspersky: 14.2 takes 12.3 and newer
    [InlineData("14.2.0.536", "14.1.0.423 {MID}", InstallStatus.RebootRequired, "kes-trung-gian\\kes_win.msi")]
    [InlineData("14.2.0.536", "12.0.0.465 {MID}", InstallStatus.Failed, null)]                       // older than what is installed
    public async Task KES_12_1_goes_straight_up_or_through_the_step_in_between(string kes, string? mid, InstallStatus status, string? ran)
    {
        var (o, runs) = await Run(new string?[] { Kit[0], "12.1.0.506 {K}", null }, new[] { Kit[0], kes + " {NEW}", Kit[2] }, mid: mid);
        Assert.Equal(status, o.Status);
        if (ran is null) Assert.Empty(runs); else Assert.Contains(ran, Assert.Single(runs));
    }

    [Fact]
    public async Task Endpoint_agent_still_goes_with_a_KES_before_12_1()
    {
        var (_, runs) = await Run(new string?[] { null, null, null }, new[] { Kit[0], "12.0.0.465 {K}", Kit[2] });
        Assert.Equal(3, runs.Length);
    }

    [Fact]
    public async Task A_failed_step_stops_the_rest_and_names_itself()
    {
        var (o, runs) = await Run(new string?[] { null, null, null }, Kit, exit: 1603);
        Assert.Equal((InstallStatus.Failed, (int?)1), (o.Status, o.ExitCode));
        Assert.Single(runs);
        Assert.Contains("Network Agent bao ma 1603", o.Message);
        Assert.Contains("Error 1920", o.Detail);                         // the MSI log's lines around the failure reach the program's log
        Assert.DoesNotContain("cuoi log", o.Detail);
    }
}
