namespace Installer.Core.Scanning;

/// <summary>Where the machine data lives (folder next to the exe today, the LAN server later): Dữ liệu tổng, the queues,
/// Sổ sửa chữa and the sổ máy quét. Screens talk to this and never to the files.</summary>
public interface IMachineData
{
    bool CanWriteMaster { get; }                       // admin key available
    List<SystemMachine> ReadMaster();                  // MasterTamperedException on a bad file/blob
    void SaveMaster(IEnumerable<SystemMachine> machines);
    (DateTimeOffset SavedAt, int Count)? MasterBackupInfo();
    void RestoreMasterBackup();
    bool MigrateMasterFromCsv(string csvPath);         // folder mode only; server returns false
    List<PendingEntry> ReadPending();
    void AddPending(IEnumerable<PendingEntry> add);
    void RemovePending(IEnumerable<string> ids);
    List<(string Ids, DateTimeOffset At)> ReadIgnored();
    void AppendIgnored(IEnumerable<string> ids, DateTimeOffset at);
    List<(DateTimeOffset At, SystemMachine Machine)> ReadRemoved();
    void AppendRemoved(IEnumerable<SystemMachine> removed);
    List<RepairRecord> ReadRepairs();
    void UpsertRepair(RepairRecord record);
    void DeleteRepair(string id);
    List<ScanBookEntry> ReadScanBook();
    void AppendScanBook(ScanBookEntry entry);
    /// <summary>Machines report the days they are on (server only).</summary>
    bool HasAttendance => false;
    IReadOnlyList<Server.PresenceRow> ReadPresence() => Array.Empty<Server.PresenceRow>();
}
