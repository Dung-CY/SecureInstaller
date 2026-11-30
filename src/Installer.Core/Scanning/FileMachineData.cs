using Installer.Core.Logging;
using Installer.Core.Vault;

namespace Installer.Core.Scanning;

/// <summary>The folder (portable vault) implementation of <see cref="IMachineData"/>, over the existing files.</summary>
public sealed class FileMachineData(VaultSession session, string root, string logsDir, string fallbackDir) : IMachineData
{
    public const string RemovedFileName = "danh-sach-bi-xoa.csv";
    readonly MasterDb _master = MasterDb.For(session);
    string P(string name) => Path.Combine(root, name);
    Guid VaultId => session.Store.Meta.VaultId;

    public bool CanWriteMaster => _master.CanWrite;
    public List<SystemMachine> ReadMaster() => _master.Read();
    public void SaveMaster(IEnumerable<SystemMachine> machines) => _master.Save(machines);
    public (DateTimeOffset SavedAt, int Count)? MasterBackupInfo() => _master.BackupInfo();
    public void RestoreMasterBackup() => _master.RestoreBackup();
    /// <param name="csvPath">A relative path (e.g. <see cref="MasterStore.FileName"/>) is taken next to the exe.</param>
    public bool MigrateMasterFromCsv(string csvPath) => _master.MigrateFromCsv(P(csvPath));

    public List<PendingEntry> ReadPending() => MasterStore.ReadPending(P(MasterStore.PendingFileName));
    public void AddPending(IEnumerable<PendingEntry> add) => MasterStore.AddPending(P(MasterStore.PendingFileName), add);
    public void RemovePending(IEnumerable<string> ids) => MasterStore.RemovePending(P(MasterStore.PendingFileName), ids);
    public List<(string Ids, DateTimeOffset At)> ReadIgnored() => MasterStore.ReadIgnored(P(MasterStore.IgnoredFileName));
    public void AppendIgnored(IEnumerable<string> ids, DateTimeOffset at) => MasterStore.AppendIgnored(P(MasterStore.IgnoredFileName), ids, at);
    public List<(DateTimeOffset At, SystemMachine Machine)> ReadRemoved() => MasterStore.ReadRemoved(P(RemovedFileName));
    public void AppendRemoved(IEnumerable<SystemMachine> removed) => MasterStore.AppendRemoved(P(RemovedFileName), removed);

    public List<RepairRecord> ReadRepairs() => RepairStore.Read(P(RepairStore.FileName));
    public void UpsertRepair(RepairRecord record) => RepairStore.Upsert(P(RepairStore.FileName), record);
    public void DeleteRepair(string id) => RepairStore.Delete(P(RepairStore.FileName), id);

    /// <summary>Both folders' books; the first time, the scans logged before the book existed are copied in from the full logs.</summary>
    public List<ScanBookEntry> ReadScanBook()
    {
        var id = VaultId; var vk = session.VaultKey;
        var book = ScanBook.ReadAll(logsDir, id, vk).Concat(ScanBook.ReadAll(fallbackDir, id, vk)).ToList();
        if (!ScanBook.IsBuilt(logsDir, id) && !ScanBook.IsBuilt(fallbackDir, id))
        {
            var old = ScanHistory.From(EncryptedLog.ReadAll(logsDir, id, vk).Concat(EncryptedLog.ReadAll(fallbackDir, id, vk)))
                .Select(h => ScanBookEntry.From(h.Ts, h.Username, h.Report)).ToList();
            var dir = ScanBook.Append(logsDir, id, vk, old, "nhat-ky-cu") ? logsDir
                : ScanBook.Append(fallbackDir, id, vk, old, "nhat-ky-cu") ? fallbackDir : null;
            if (dir != null) ScanBook.MarkBuilt(dir, id);
            book.AddRange(old);
        }
        return book;
    }

    public void AppendScanBook(ScanBookEntry entry)
    {
        var line = new[] { entry };
        if (!ScanBook.Append(logsDir, VaultId, session.VaultKey, line)) ScanBook.Append(fallbackDir, VaultId, session.VaultKey, line);
    }
}
