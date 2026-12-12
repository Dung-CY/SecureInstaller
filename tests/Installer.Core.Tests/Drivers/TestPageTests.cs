using Installer.Core.Drivers;
using Installer.Core.Errors;

namespace Installer.Core.Tests.Drivers;

/// <summary>Only the query and the answer are tested: nothing is ever printed here.</summary>
public class TestPageTests
{
    [Fact]
    public void The_queue_name_is_escaped() =>
        Assert.Equal(@"SELECT * FROM Win32_Printer WHERE Name = '\\\\PC1\\Máy in của \'Văn\''", WindowsTestPage.Query(@"\\PC1\Máy in của 'Văn'"));

    [Fact]
    public void Windows_refusals_are_told_plainly()
    {
        WindowsTestPage.Check(0);
        Assert.Equal(Strings.TestPageDenied, Assert.Throws<UserMessageException>(() => WindowsTestPage.Check(5)).Message);
        Assert.Equal("Windows không in thử được (mã 0x709)", Assert.Throws<UserMessageException>(() => WindowsTestPage.Check(0x709)).Message);
    }
}
