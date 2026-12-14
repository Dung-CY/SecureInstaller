using System.Xml.Linq;
using Installer.Core.Platform;

namespace Installer.Core.Tests.Platform;

public class BackgroundTaskTests
{
    const string Exe = @"C:\Program Files\A & B\SecureInstaller.exe";

    [Fact]
    public void It_is_registered_once_and_again_only_for_another_program()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));
        string? stored = null;
        var created = 0;
        (int, string) Run(string[] a)
        {
            if (a[0] == "/Query") return stored is null ? (1, "ERROR") : (0, stored);
            created++;
            stored = File.ReadAllText(a[Array.IndexOf(a, "/XML") + 1]);
            return (0, "");
        }
        BackgroundTask.Ensure(Exe, Run, tmp);
        BackgroundTask.Ensure(Exe, Run, tmp);
        Assert.Equal(1, created);
        BackgroundTask.Ensure(@"D:\x\SecureInstaller.exe", Run, tmp);
        Assert.Equal(2, created);
        Assert.Throws<InvalidOperationException>(() => BackgroundTask.Ensure(Exe, a => (1, "denied"), tmp));
    }

    [Theory]
    [InlineData(180)]
    [InlineData(779)]
    public void Its_xml_is_valid_and_runs_as_system(int seconds)
    {
        var x = XDocument.Parse(BackgroundTask.Xml(Exe, TimeSpan.FromSeconds(seconds)));
        string One(string n) => x.Descendants().First(e => e.Name.LocalName == n).Value;
        Assert.Equal((Exe, "--background", "S-1-5-18"), (One("Command"), One("Arguments"), One("UserId")));
        Assert.True(DateTime.TryParse(One("StartBoundary"), out _));
        Assert.Contains("EventID=27", One("Subscription"));
    }
}
