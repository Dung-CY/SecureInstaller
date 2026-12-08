using Installer.Core.Install;
using Installer.Core.Model;
using Installer.Core.Versioning;

namespace Installer.Core.Tests.Install;

public class UpgradeRunnerTests
{
    static readonly IProgress<InstallProgress> NoProgress = new Progress<InstallProgress>();
    static readonly InstallOutcome Ok = new(InstallStatus.Success, 0, "ok");

    static PackageEntry Pkg(string version, string? below = null, string rx = "^App$") =>
        new("p1", "App", version, InstallerType.Exe, "a.exe", "", null, 60, new DetectRule(null, rx), new(), new(), new(),
            "b", "s", "k", UninstallBelow: below);

    static InstalledApp Row(string v, string key = "K", bool sys = false) => new("App", v, key, true, false, SystemComponent: sys);

    sealed class Rig
    {
        public List<InstalledApp> Rows = new();
        public Func<DetectRule?, IReadOnlyList<InstalledApp>>? Find;
        public List<string> Removed = new(), Notes = new();
        public int Installs;
        public InstallOutcome RemoveResult = Ok;
        public UpgradeRunner Make() => new(Find ?? (_ => Rows),
            (_, _, _) => { Installs++; return Task.FromResult(Ok); },
            (_, r, _, _) => { Removed.Add(r.DisplayVersion!); return Task.FromResult(RemoveResult); },
            (_, n) => Notes.Add(n));
    }

    [Fact]
    public async Task Without_rule_installs_in_place_and_removes_nothing()
    {
        var rig = new Rig { Rows = { Row("1.0") } };
        var p = Pkg("2.0");
        var o = await rig.Make().RunAsync(p, new[] { p }, NoProgress, default);
        Assert.Equal(InstallStatus.Success, o.Status);
        Assert.Empty(rig.Removed);
        Assert.Equal(1, rig.Installs);
    }

    [Fact]
    public async Task Rule_removes_only_older_rows_then_installs()
    {
        var rig = new Rig { Rows = { Row("1.0", "A"), Row("3.0", "B"), Row("x", "C") } };
        var p = Pkg("3.0", "3.0");
        await rig.Make().RunAsync(p, new[] { p }, NoProgress, default);
        Assert.Equal(new[] { "1.0" }, rig.Removed);
        Assert.Equal(1, rig.Installs);
    }

    [Fact]
    public async Task Failed_removal_stops_before_install_with_the_message()
    {
        var rig = new Rig { Rows = { Row("1.0") }, RemoveResult = new(InstallStatus.Failed, 1, "x") };
        var p = Pkg("3.0", "3.0");
        var o = await rig.Make().RunAsync(p, new[] { p }, NoProgress, default);
        Assert.Equal(InstallStatus.Failed, o.Status);
        Assert.Equal(string.Format(Strings.UpdateUninstallOldFailed, "1.0"), o.Message);
        Assert.Equal(0, rig.Installs);
    }

    [Fact]
    public async Task Old_rows_found_through_previous_versions_even_when_renamed()
    {
        var old = Pkg("1.0", rx: "^Old App$");
        var p = Pkg("3.0", "3.0");
        var rig = new Rig { Find = d => d?.DisplayNameRegex == "^Old App$" ? new[] { Row("1.0", "Old") } : new List<InstalledApp>() };
        await rig.Make().RunAsync(p, new[] { old, p }, NoProgress, default);
        Assert.Equal(new[] { "1.0" }, rig.Removed);
    }

    [Fact]
    public async Task Leftover_after_install_is_noted_not_removed()
    {
        var rig = new Rig { Rows = { Row("1.0", "A"), Row("2.0", "B") } };
        var p = Pkg("2.0");
        await rig.Make().RunAsync(p, new[] { p }, NoProgress, default);
        Assert.Equal(new[] { string.Format(Strings.UpdateLeftover, "1.0") }, rig.Notes);
        Assert.Empty(rig.Removed);
    }

    [Fact]
    public async Task System_component_rows_are_ignored()
    {
        var rig = new Rig { Rows = { Row("1.0", "A", sys: true) } };
        var p = Pkg("3.0", "3.0");
        await rig.Make().RunAsync(p, new[] { p }, NoProgress, default);
        Assert.Empty(rig.Removed);
        Assert.Empty(rig.Notes);
    }

    [Fact]
    public async Task Rows_are_looked_up_only_by_each_versions_detect_rule()
    {
        var old = Pkg("1.0", rx: "^Old App$");
        var p = Pkg("3.0", "3.0");
        var asked = new List<DetectRule?>();
        var rig = new Rig { Find = d => { asked.Add(d); return new List<InstalledApp>(); } };
        await rig.Make().RunAsync(p, new[] { old, p }, NoProgress, default);
        Assert.All(asked, d => Assert.True(ReferenceEquals(d, old.Detect) || ReferenceEquals(d, p.Detect)));
    }

    [Fact]
    public async Task Newer_or_unreadable_rows_are_not_noted_as_leftovers()
    {
        var rig = new Rig { Rows = { Row("3.0", "A"), Row("x", "B") } };
        var p = Pkg("2.0");
        await rig.Make().RunAsync(p, new[] { p }, NoProgress, default);
        Assert.Empty(rig.Notes);
    }

    [Fact]
    public async Task Failing_lookup_after_install_keeps_the_success()
    {
        var calls = 0;
        var rig = new Rig { Find = _ => ++calls > 0 ? throw new IOException("registry") : new List<InstalledApp>() };
        var p = Pkg("2.0");
        var o = await rig.Make().RunAsync(p, new[] { p }, NoProgress, default);
        Assert.Equal(InstallStatus.Success, o.Status);
    }
}
