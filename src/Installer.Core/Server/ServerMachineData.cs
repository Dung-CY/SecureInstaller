using Installer.Core.Platform;
using Installer.Core.Scanning;

namespace Installer.Core.Server;

/// <summary>The machine screens' data over the server API. Members are synchronous (the interface is); every client call
/// uses ConfigureAwait(false) and a 30 s bound, so blocking on it cannot deadlock or hang.</summary>
public sealed class ServerMachineData(ServerClient client, byte[] signingPublicSpki, byte[]? signingPrivateKey) : IMachineData
{
    const int Batch = 500; // the server refuses bigger batches

    static T Run<T>(Task<T> t) => t.GetAwaiter().GetResult();
    static void Run(Task t) => t.GetAwaiter().GetResult();

    static void InChunks<T>(IEnumerable<T> items, Func<T[], Task> send)
    {
        foreach (var chunk in items.Chunk(Batch)) Run(send(chunk));
    }

    public bool CanWriteMaster => signingPrivateKey is not null;

    public List<SystemMachine> ReadMaster() =>
        Run(client.GetMasterAsync()) is { } b ? MasterSigner.Open(b.Json, b.SigB64, signingPublicSpki).Machines : new();

    public void SaveMaster(IEnumerable<SystemMachine> machines)
    {
        if (signingPrivateKey is null) throw new UnauthorizedAccessException();
        var (json, sig) = MasterSigner.Sign(machines, Clock.Now, signingPrivateKey);
        Run(client.PutMasterAsync(new(json, sig)));
    }

    public (DateTimeOffset SavedAt, int Count)? MasterBackupInfo() =>
        Run(client.GetMasterBackupInfoAsync()) is { } i ? (i.SavedAt, i.Count) : null;

    public void RestoreMasterBackup() => Run(client.RestoreMasterAsync());

    public bool HasAttendance => true;
    public IReadOnlyList<PresenceRow> ReadPresence() => Run(client.GetPresenceAsync());

    public bool MigrateMasterFromCsv(string csvPath) => false;

    public List<PendingEntry> ReadPending() =>
        Run(client.GetPendingAsync()).Select(d => new PendingEntry(d.At, d.Source, d.Machine, d.Edited)).ToList();

    public void AddPending(IEnumerable<PendingEntry> add) =>
        InChunks(add.Select(e => new PendingDto(e.At, e.Source, e.Machine, e.Edited)), client.AddPendingAsync);

    public void RemovePending(IEnumerable<string> ids) => InChunks(ids, client.RemovePendingAsync);

    public List<(string Ids, DateTimeOffset At)> ReadIgnored() =>
        Run(client.GetIgnoredAsync()).Select(d => (d.Ids, d.At)).ToList();

    public void AppendIgnored(IEnumerable<string> ids, DateTimeOffset at) =>
        InChunks(ids.Select(i => new IgnoredDto(i, at)), client.AppendIgnoredAsync);

    public List<(DateTimeOffset At, SystemMachine Machine)> ReadRemoved() =>
        Run(client.GetRemovedAsync()).Select(d => (d.At, d.Machine)).ToList();

    public void AppendRemoved(IEnumerable<SystemMachine> removed)
    {
        var at = Clock.Now;
        InChunks(removed.Select(m => new RemovedDto(at, m)), client.AppendRemovedAsync);
    }

    public List<RepairRecord> ReadRepairs() => Run(client.GetRepairsAsync()).ToList();
    public void UpsertRepair(RepairRecord record) => Run(client.UpsertRepairAsync(record));
    public void DeleteRepair(string id) => Run(client.DeleteRepairAsync(id));
    public List<ScanBookEntry> ReadScanBook() => Run(client.GetScanBookAsync()).ToList();
    public void AppendScanBook(ScanBookEntry entry) => Run(client.AppendScanBookAsync(entry));
}
