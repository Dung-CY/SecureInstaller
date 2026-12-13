using Installer.Core.Platform;

namespace Installer.Core.Tests.Platform;

public class ClockTests
{
    static readonly DateTimeOffset Pc = new(2026, 12, 13, 8, 0, 0, TimeSpan.FromHours(7));

    [Theory]
    [InlineData(0)] [InlineData(119)] [InlineData(-120)]
    public void A_small_difference_keeps_the_pcs_time(int seconds) =>
        Assert.Equal(TimeSpan.Zero, Clock.Offset(Pc.AddSeconds(seconds), Pc));

    [Theory]
    [InlineData(121)] [InlineData(-86400 * 900)]
    public void A_larger_one_follows_the_server(int seconds) =>
        Assert.Equal(Pc.AddSeconds(seconds), Pc + Clock.Offset(Pc.AddSeconds(seconds).ToUniversalTime(), Pc));
}
