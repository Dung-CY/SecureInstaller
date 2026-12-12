using System.Diagnostics.Eventing.Reader;

namespace Installer.Core.Platform;

public sealed class EventLogReader : IEventLogReader
{
    public IReadOnlyList<EventRecordInfo> Read(string logName, int[] ids, int max = 2000) => Query(logName, $"*[System[({Ids(ids)})]]", max, out _);

    public IReadOnlyList<EventRecordInfo>? ReadRecent(string logName, int[] ids, TimeSpan window)
    {
        try
        {
            using var config = new EventLogConfiguration(logName);
            if (!config.IsEnabled) return null;
        }
        catch (Exception) { return null; }
        var all = Query(logName, $"*[System[({Ids(ids)}) and TimeCreated[timediff(@SystemTime) <= {(long)window.TotalMilliseconds}]]]", int.MaxValue, out var complete);
        return complete ? all : null;
    }

    static string Ids(int[] ids) => string.Join(" or ", ids.Select(i => $"EventID={i}"));

    static List<EventRecordInfo> Query(string logName, string xpath, int max, out bool complete)
    {
        try
        {
            using var reader = new System.Diagnostics.Eventing.Reader.EventLogReader(
                new EventLogQuery(logName, PathType.LogName, xpath) { ReverseDirection = true });
            return Collect(reader.ReadEvent, max, out complete);
        }
        catch (Exception) { complete = false; return new(); }   // missing/disabled log or no rights
    }

    /// <summary>complete: false when the log or one of its records could not be read; what was read is returned anyway.</summary>
    internal static List<EventRecordInfo> Collect(Func<EventRecord?> next, int max, out bool complete)
    {
        complete = true;
        var result = new List<EventRecordInfo>();
        try
        {
            while (result.Count < max && next() is { } rec)
            {
                using (rec)
                {
                    try
                    {
                        if (rec.TimeCreated is not { } t) continue;
                        result.Add(new EventRecordInfo(rec.Id, t.ToLocalTime(),
                            rec.Properties.Select(p => p.Value).ToList(), rec.ProviderName));
                    }
                    catch (EventLogException) { complete = false; }
                }
            }
        }
        catch (Exception) { complete = false; }
        return result;
    }
}
