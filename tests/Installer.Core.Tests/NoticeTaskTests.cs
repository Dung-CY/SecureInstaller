using System.Xml.Linq;
using Installer.Core.Platform;

namespace Installer.Core.Tests;

public class NoticeTaskTests
{
    const string Exe = @"C:\Program Files\A & B\SecureInstaller.ThongBao.exe";

    static (Func<string[], (int, string)> Run, Func<int> Created) Fake()
    {
        string? stored = null;
        var created = 0;
        (int, string) Run(string[] a)
        {
            if (a[0] == "/Query") return stored is null ? (1, "ERROR") : (0, stored);
            created++;
            stored = File.ReadAllText(a[Array.IndexOf(a, "/XML") + 1]);
            return (0, "");
        }
        return (Run, () => created);
    }

    [Fact]
    public void Xml_runs_for_users_without_elevation()
    {
        var x = XDocument.Parse(NoticeTask.Xml(Exe));
        string One(string n) => x.Descendants().First(e => e.Name.LocalName == n).Value;
        Assert.Equal(("S-1-5-32-545", "LeastPrivilege", Exe, "PT4H"), (One("GroupId"), One("RunLevel"), One("Command"), One("Interval")));
        Assert.Equal("PT4H", One("ExecutionTimeLimit"));   // a Quan trọng box stays until pressed
        Assert.Contains("v2 ", One("Description"));
        Assert.Contains(x.Descendants(), e => e.Name.LocalName == "LogonTrigger");
        Assert.DoesNotContain(x.Descendants(), e => e.Name.LocalName == "Arguments");
    }

    [Fact]
    public void Ensure_skips_when_same_exe()
    {
        var (run, created) = Fake();
        var tmp = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));
        NoticeTask.Ensure(Exe, run, tmp);
        NoticeTask.Ensure(Exe, run, tmp);
        Assert.Equal(1, created());
    }

    [Fact]
    public void Ensure_recreates_when_exe_moved()
    {
        var (run, created) = Fake();
        var tmp = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));
        NoticeTask.Ensure(Exe, run, tmp);
        NoticeTask.Ensure(@"D:\x\SecureInstaller.ThongBao.exe", run, tmp);
        Assert.Equal(2, created());
        Assert.Throws<InvalidOperationException>(() => NoticeTask.Ensure(Exe, a => (1, "denied"), tmp));
    }
}
