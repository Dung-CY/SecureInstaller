using Installer.Core.Server;

namespace Installer.Core.Scanning;

/// <summary>How often a machine was on in the last 30 days: from 15 days, 1–14, none, or it never reported at all.</summary>
public enum ActivityLevel { Regular, Occasional, Inactive, Never }

/// <summary>One machine's attendance: days with a report in the last 30, and the newest one (null = never reported).</summary>
public sealed record Attendance(int Days, DateOnly? Last)
{
    public const int RegularDays = 15;

    public ActivityLevel Level => Last is null ? ActivityLevel.Never : Days >= RegularDays ? ActivityLevel.Regular
        : Days > 0 ? ActivityLevel.Occasional : ActivityLevel.Inactive;

    public static string Text(ActivityLevel level) => level switch
    {
        ActivityLevel.Regular => "Thường xuyên",
        ActivityLevel.Occasional => "Không thường xuyên",
        ActivityLevel.Inactive => "Không hoạt động",
        _ => "Chưa từng điểm danh",
    };

    /// <summary>Looks machines up in the reports. One PC may have several rows there (a network card or disk it could not read
    /// one morning gives another key), so the days of every compatible row are joined.</summary>
    public static Func<string?, Attendance> Lookup(IReadOnlyList<PresenceRow> rows)
    {
        var index = new MachineIndex(rows.Select(r => new SystemMachine(r.Unit, r.Host, r.Ids)).ToList());
        return ids =>
        {
            var mine = index.AllCompatible(ids).Select(i => rows[i]).ToList();
            return mine.Count == 0 ? new(0, null) : new(mine.SelectMany(r => r.Days).Distinct().Count(), mine.Max(r => r.Last));
        };
    }
}
