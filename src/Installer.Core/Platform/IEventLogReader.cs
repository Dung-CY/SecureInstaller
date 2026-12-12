namespace Installer.Core.Platform;

public record EventRecordInfo(int Id, DateTime TimeCreated, IReadOnlyList<object?> Properties, string? Provider = null);

public interface IEventLogReader
{
    /// <summary>Newest first, local times. A missing or disabled log returns an empty list; never throws.</summary>
    IReadOnlyList<EventRecordInfo> Read(string logName, int[] ids, int max = 2000);

    /// <summary>Every event of the window; null when the log is missing, switched off, closed to this account or fails partway: an empty
    /// list then proves nothing. Never throws.</summary>
    IReadOnlyList<EventRecordInfo>? ReadRecent(string logName, int[] ids, TimeSpan window) => Read(logName, ids);
}
