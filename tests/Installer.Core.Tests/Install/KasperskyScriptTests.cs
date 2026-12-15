using System.Text;
using System.Text.RegularExpressions;
using Installer.Core.Install;
using Installer.Core.Model;

namespace Installer.Core.Tests.Install;

/// <summary>samples/Script-mau/7a-cai-network-agent.ps1 and 7b-cai-kes.ps1 with their "may" region (registry, MSI reading, msiexec) replaced
/// by fakes: nothing is installed.</summary>
public sealed class KasperskyScriptTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "Dự án kas " + Guid.NewGuid().ToString("N")[..8]);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    static string Source(string name, [System.Runtime.CompilerServices.CallerFilePath] string me = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(me)!, "..", "..", "..", "samples", "Script-mau", name)));

    /// <param name="old">"version code" on the machine, or null.</param>
    /// <param name="kit">"version code" of the kit's MSI, or null when it cannot be read.</param>
    /// <param name="exits">msiexec exit codes, one per call in order (the last repeats).</param>
    async Task<(InstallOutcome Outcome, string[] Runs)> Run(string script, string msi, string? old, string? kit, params int[] exits)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_dir, msi))!);
        File.WriteAllText(Path.Combine(_dir, msi), "");
        static string Val(string? s) => s is null ? "$null" : $"@{{ Ban = [version]'{s.Split(' ')[0]}'; Ma = '{s.Split(' ')[1]}' }}";
        var codes = string.Join(",", exits.DefaultIfEmpty(0));
        var fakes = $$"""
            # the names as Windows lists them: KES 14.2 writes a no-break space after "Kaspersky"
            function Get-DaCai($mau) { if (-not ("Kaspersky$([char]0xA0)Endpoint Security for Windows" -match $mau -or 'Kaspersky Security Center Network Agent' -match $mau)) { throw "mau $mau" }; {{Val(old)}} }
            function Get-BoCai($file) { {{(kit is null ? "throw 'hong'" : Val(kit))}} }
            $script:lan = 0
            function Invoke-Msi($thamSo) { Add-Content (Join-Path $PSScriptRoot 'runs.txt') $thamSo; if ($thamSo -match '/l\*v "([^"]+)"') { Set-Content $matches[1] 'dau log', 'Error 1920. Service failed to start', 'Action ended: Return value 3.', 'cuoi log' -Encoding Unicode }
                $m = @({{codes}}); $c = $m[[Math]::Min($script:lan, $m.Count - 1)]; $script:lan++; $c }
            """;
        var src = Source(script).Replace("$env:ProgramData", "$PSScriptRoot");
        var text = Regex.Replace(src, "#region may.*?#endregion", _ => fakes, RegexOptions.Singleline);
        Assert.NotEqual(src, text);
        var path = Path.Combine(_dir, "cai.ps1");
        File.WriteAllText(path, text, new UTF8Encoding(true));
        var o = await new ScriptRunner().RunAsync(new InstallRequest(InstallerType.Script, path, "", null, TimeSpan.FromSeconds(60)), new Progress<InstallProgress>(), default);
        var runs = Path.Combine(_dir, "runs.txt");
        return (o, File.Exists(runs) ? File.ReadAllLines(runs) : []);
    }

    Task<(InstallOutcome, string[])> Agent(string? old, string? kit = "17.0.0.3992 {NA17}", params int[] exits) => Run("7a-cai-network-agent.ps1", @"nagent\Kaspersky Network Agent.msi", old, kit, exits);
    Task<(InstallOutcome, string[])> Kes(string? old, string? kit = "14.2.0.536 {KES142}", params int[] exits) => Run("7b-cai-kes.ps1", @"kes\kes_win.msi", old, kit, exits);

    [Fact]
    public async Task Network_agent_is_installed_with_the_server_address_upgraded_in_place_and_left_alone_when_current()
    {
        var (o, runs) = await Agent(null);
        Assert.Equal(InstallStatus.Success, o.Status);
        Assert.Contains("Kaspersky Network Agent.msi\" EULA=1 SERVERADDRESS=192.168.1.10 LAUNCHPROGRAM=1 /qn", Assert.Single(runs));

        File.Delete(Path.Combine(_dir, "runs.txt"));
        (o, runs) = await Agent("15.1.0.20748 {NA17}");
        Assert.EndsWith("REINSTALL=ALL REINSTALLMODE=vomus", Assert.Single(runs));   // same product code: without it Windows answers 1638

        File.Delete(Path.Combine(_dir, "runs.txt"));
        (o, runs) = await Agent("17.0.0.3992 {NA17}");
        Assert.Equal(InstallStatus.Success, o.Status);
        Assert.Empty(runs);
    }

    [Fact]
    public async Task A_failed_network_agent_names_itself_and_brings_the_msi_log_lines()
    {
        var (o, runs) = await Agent(null, exits: 1603);
        Assert.Equal((InstallStatus.Failed, (int?)1), (o.Status, o.ExitCode));
        Assert.Contains("Network Agent bao ma 1603", o.Message);
        Assert.Contains("Error 1920", o.Detail);
        Assert.DoesNotContain("cuoi log", o.Detail);
    }

    [Fact]
    public async Task KES_new_machine_gets_it_and_same_or_newer_is_left_alone()
    {
        var (o, runs) = await Kes(null);
        Assert.Equal(InstallStatus.Success, o.Status);
        Assert.Contains("kes_win.msi\" EULA=1 PRIVACYPOLICY=1 KSN=1 SKIPPRODUCTCHECK=1 /qn", Assert.Single(runs));

        File.Delete(Path.Combine(_dir, "runs.txt"));
        (o, runs) = await Kes("14.2.0.536 {KES142}");
        Assert.Equal(InstallStatus.Success, o.Status);
        Assert.Empty(runs);
    }

    [Fact]
    public async Task KES_that_14_2_takes_is_upgraded_in_place_without_removing_it()
    {
        var (o, runs) = await Kes("12.9.0.384 {KES129}", exits: 3010);
        Assert.Equal(InstallStatus.RebootRequired, o.Status);
        Assert.DoesNotContain("/x", Assert.Single(runs));
    }

    [Fact]
    public async Task KES_12_1_is_removed_then_14_2_installed_at_once()
    {
        var (o, runs) = await Kes("12.1.0.506 {KES121}");
        Assert.Equal(InstallStatus.Success, o.Status);
        Assert.Equal(2, runs.Length);
        Assert.StartsWith("/x {KES121} /qn", runs[0]);
        Assert.Contains("kes_win.msi", runs[1]);
        Assert.Contains("go KES 12.1.0.506", o.Detail);
    }

    [Fact]
    public async Task An_unreadable_kit_never_removes_the_old_KES()
    {
        var (o, runs) = await Kes("12.1.0.506 {KES121}", kit: null);
        Assert.Equal(InstallStatus.Failed, o.Status);
        Assert.Empty(runs);
        Assert.Contains("bo cai bi hong", o.Message);
    }

    [Fact]
    public async Task A_failed_removal_keeps_the_old_KES_and_says_so()
    {
        var (o, runs) = await Kes("12.1.0.506 {KES121}", exits: 1603);
        Assert.Equal(InstallStatus.Failed, o.Status);
        Assert.Single(runs);
        Assert.Contains("van con KES 12.1.0.506", o.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3010)]
    public async Task A_failed_install_after_the_removal_warns_that_the_machine_has_no_Kaspersky(int removal)
    {
        var (o, runs) = await Kes("12.1.0.506 {KES121}", exits: [removal, 1603]);
        Assert.Equal(InstallStatus.Failed, o.Status);
        Assert.Equal(2, runs.Length);
        Assert.Contains("MAY DANG KHONG CO KASPERSKY", o.Message);
    }
}
