namespace Installer.Core.Platform;

public record EventRecordInfo(int Id, DateTime TimeCreated, IReadOnlyList<object?> Properties, string? Provider = null);

public interface IEventLogReader
{
    /// <summary>Newest first, local times. A missing or disabled log returns an empty list; never throws.</summary>
    IReadOnlyList<EventRecordInfo> Read(string logName, int[] ids, int max = 2000);

    /// <summary>False when the log is missing, switched off or closed to this account: an empty Read then proves nothing.</summary>
    bool CanRead(string logName) => true;
}
