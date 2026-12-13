namespace Installer.Core.Platform;

/// <summary>The time written into logs, scans and lists: this PC's, or the server's when the two differ by more than two minutes
/// (a dead CMOS battery, a wrong time zone). Windows' own clock is never changed.</summary>
public static class Clock
{
    public static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(2);

    static long _offsetTicks;

    public static DateTimeOffset Now => DateTimeOffset.Now.AddTicks(Interlocked.Read(ref _offsetTicks));
    public static DateTime Today => Now.Date;

    /// <summary>Told the Date header of every server answer, so a clock corrected during the session is noticed too.</summary>
    internal static void Learn(DateTimeOffset? server)
    {
        if (server is { } s) Interlocked.Exchange(ref _offsetTicks, Offset(s, DateTimeOffset.UtcNow).Ticks);
    }

    internal static TimeSpan Offset(DateTimeOffset server, DateTimeOffset pc) => (server - pc).Duration() > Tolerance ? server - pc : TimeSpan.Zero;
}
