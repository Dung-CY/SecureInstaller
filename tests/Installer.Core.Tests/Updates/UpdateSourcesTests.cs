using Installer.Core.Model;
using Installer.Core.Updates;
using Installer.Core.Versioning;

namespace Installer.Core.Tests.Updates;

public class UpdateSourcesTests
{
    static PackageEntry Pkg() => new("a", "A", "1.0", InstallerType.Zip, "a.zip", "", null, 60, new DetectRule(null, "^A$"),
        new(), new(), new(), "b.enc", "00", "AA==");

    [Theory]
    [InlineData(null, UpdateSourceKind.Manual)] [InlineData("manual", UpdateSourceKind.Manual)]
    [InlineData("winget:Google.Chrome", UpdateSourceKind.Winget)] [InlineData("url:https://x/a.zip#bin/setup.exe", UpdateSourceKind.Url)]
    [InlineData("external", UpdateSourceKind.External)] [InlineData("pinned", UpdateSourceKind.Pinned)] [InlineData("rác", UpdateSourceKind.Manual)]
    public void Kind_is_read_from_the_source(string? s, UpdateSourceKind k) => Assert.Equal(k, UpdateSources.KindOf(s));

    [Fact] public void External_and_pinned_turn_older_and_newer_into_installed()
    {
        var p = Pkg() with { UpdateSource = UpdateSources.External };
        Assert.Equal(VersionStatus.Equal, UpdateSources.Effective(p, VersionStatus.Older));
        Assert.Equal(VersionStatus.Equal, UpdateSources.Effective(p, VersionStatus.Newer));
        Assert.Equal(VersionStatus.NotInstalled, UpdateSources.Effective(p, VersionStatus.NotInstalled));
        Assert.Equal(VersionStatus.Older, UpdateSources.Effective(Pkg(), VersionStatus.Older));
    }
    [Fact] public void Url_keeps_the_zip_entry() => Assert.Equal("url:https://x/a.zip#bin/setup.exe", UpdateSources.Url("https://x/a.zip", "bin/setup.exe"));
}
