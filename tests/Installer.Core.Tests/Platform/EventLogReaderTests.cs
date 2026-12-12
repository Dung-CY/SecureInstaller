using System.Diagnostics.Eventing.Reader;
using Xunit;

namespace Installer.Core.Tests.Platform;

public class EventLogReaderTests
{
    [Fact]
    public void A_read_failing_partway_is_not_complete()
    {
        var all = Installer.Core.Platform.EventLogReader.Collect(() => null, 10, out var complete);
        Assert.Empty(all);
        Assert.True(complete);
        Installer.Core.Platform.EventLogReader.Collect(() => throw new EventLogException(), 10, out complete);
        Assert.False(complete);
    }
}
