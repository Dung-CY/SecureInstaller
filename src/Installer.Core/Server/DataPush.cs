using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Installer.Core.Errors;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Scanning;
using Installer.Core.Vault;

namespace Installer.Core.Server;

public sealed record DataPushReport(int Master, int MasterBackup, int Pending, int Ignored, int Removed, int Repairs, int ScanBook, int Logs, int SkippedRows);

/// <summary>
/// Moves a folder vault's machine data (Dữ liệu tổng and its backup, the three queues, Sổ sửa chữa, the sổ máy quét, the logs)
/// onto a server that push-server already filled. Reads the folder only, never writes to it. Every server write is repeatable
/// (logs by id, the rest skip exact duplicates or upsert), so an interrupted import is finished by running it again with continueImport.
/// </summary>
public static class DataPush
{
    const int Batch = 500;                 // the server refuses bigger batches
    const int MaxBatchBytes = 8 << 20;     // scan logs carry a whole report; stays well under the server's 30 MB request limit

    /// <summary>Lowercase hex SHA-256 of the entry serialized with <see cref="Json.Options"/> (UTF-8, snake_case names in record
    /// order, indented, enums as snake_case strings, Ts in ISO 8601 with the offset the old log stored). The same entry gets the
    /// same id on every run and machine, so a resend is ignored by the server.</summary>
    public static string LogId(LogEntry e) => Hex(JsonSerializer.SerializeToUtf8Bytes(e, Json.Options));

    static string Hex(byte[] json) => Convert.ToHexString(SHA256.HashData(json)).ToLowerInvariant();

    public static async Task<DataPushReport> RunAsync(VaultSession old, string root, ServerClient admin, bool continueImport,
        IProgress<string>? progress, CancellationToken ct)
    {
        var key = old.SigningPrivateKey ?? throw new NotAdminException("Chỉ quản trị viên mới được thực hiện thao tác này");
        var meta = old.Store.Meta;
        var vk = old.VaultKey;
        var logsDir = Path.Combine(root, "logs");

        // 1. Everything but the logs is read before the first call to the server.
        progress?.Report("Đang đọc dữ liệu kho cũ…");
        (MasterDb.Payload? Current, MasterDb.Payload? Backup) master;
        try { master = new MasterDb(Path.Combine(root, "vault"), vk, Convert.FromBase64String(meta.SigningPublicKeyB64), key).ReadWithBackup(); }
        catch (MasterTamperedException) { throw new UserMessageException(Strings.ImportMasterBroken); }

        var skipped = 0;
        List<T> FromCsv<T>(string name, Func<string, List<T>> read)
        {
            var path = Path.Combine(root, name);
            if (!File.Exists(path)) return new();
            MasterStore.RequireReadable(path);   // a locked file would otherwise read as empty
            var list = read(path);
            // the readers drop rows they cannot read (no identifiers, no date): header + data rows - read rows
            skipped += Math.Max(0, Csv.Parse(path).Count - 1 - list.Count);
            return list;
        }
        var pending = FromCsv(MasterStore.PendingFileName, MasterStore.ReadPending);
        var ignored = FromCsv(MasterStore.IgnoredFileName, MasterStore.ReadIgnored);
        var removed = FromCsv(FileMachineData.RemovedFileName, MasterStore.ReadRemoved);
        var repairs = FromCsv(RepairStore.FileName, RepairStore.Read);

        // Like FileMachineData.ReadScanBook, the scans logged before the book existed are added, but in memory only:
        // that method writes the book and its marker into the folder. One entry at a time, so full reports are not kept.
        var book = ScanBook.ReadAll(logsDir, meta.VaultId, vk);
        if (!ScanBook.IsBuilt(logsDir, meta.VaultId))
        {
            // only the scans older than the book: a later scan is in the book already, under its own (slightly different) time
            var before = book.Count > 0 ? book.Min(e => e.Ts) : DateTimeOffset.MaxValue;
            book.AddRange(EncryptedLog.ReadAll(logsDir, meta.VaultId, vk).SelectMany(e => ScanHistory.From(new[] { e }))
                .Where(h => h.Ts < before).Select(h => ScanBookEntry.From(h.Ts, h.Username, h.Report)));
        }

        // 2. The server must hold this vault (push-server) and, unless continuing, no live machine data.
        var state = await admin.GetAdminStateAsync(ct).ConfigureAwait(false);
        if (!state.HasCatalog || state.VaultId != meta.VaultId) throw new UserMessageException(Strings.ImportNeedsVault);
        var live = await admin.GetImportLiveAsync(ct).ConfigureAwait(false);
        if ((live.Master > 0 || live.Repairs > 0) && !continueImport) throw new UserMessageException(Strings.ServerHasData);
        // --continue only finishes an import: once the server's list is not one this folder sent (an approval changed it), re-sending would overwrite newer data.
        if (continueImport && live.Master > 0)
        {
            DateTimeOffset? onServer;
            try { onServer = await admin.GetMasterAsync().ConfigureAwait(false) is { } b ? MasterSigner.Open(b.Json, b.SigB64, Convert.FromBase64String(meta.SigningPublicKeyB64)).SavedAt : null; }
            catch (MasterTamperedException) { onServer = null; }
            if (onServer is not { } at || (at != master.Current?.SavedAt && at != master.Backup?.SavedAt)) throw new UserMessageException(Strings.ImportTooLate);
        }

        // 3. A refused batch (400, or 413 too big) is sent again one entry at a time; the entries still refused are skipped and named.
        async Task<int> Send<T>(string what, IEnumerable<T[]> batches, Func<T[], Task> send, Func<T, string> name)
        {
            async Task<bool> Try(T[] items)
            {
                try { await send(items).ConfigureAwait(false); return true; }
                catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge) { return false; }   // too big for the server: skipped and named, never blocks every rerun
            }
            progress?.Report($"Đang gửi {what}…");
            var sent = 0;
            foreach (var b in batches)
            {
                ct.ThrowIfCancellationRequested();
                if (await Try(b).ConfigureAwait(false)) { sent += b.Length; continue; }
                foreach (var one in b)
                    if (b.Length > 1 && await Try(new[] { one }).ConfigureAwait(false)) sent++;
                    else { skipped++; progress?.Report($"Bỏ qua {what} {name(one)}: máy chủ không nhận."); }
            }
            return sent;
        }

        var logs = await Send("nhật ký", LogBatches(EncryptedLog.ReadAll(logsDir, meta.VaultId, vk)), b => admin.ImportLogsAsync(b, ct),
            u => $"{u.Entry.Ts:yyyy-MM-dd HH:mm} {u.Entry.Username} {u.Entry.Action} {u.Entry.PackageId}".TrimEnd()).ConfigureAwait(false);
        var scans = await Send("sổ máy quét", book.Chunk(Batch), b => admin.ImportScanBookAsync(b, ct),
            e => $"{e.Ts:yyyy-MM-dd HH:mm} {e.Host}").ConfigureAwait(false);
        var ign = await Send("danh sách bỏ qua", ignored.Select(i => new IgnoredDto(i.Ids, i.At)).Chunk(Batch), admin.AppendIgnoredAsync,
            d => d.Ids).ConfigureAwait(false);
        var rem = await Send("danh sách đã xóa", removed.Select(r => new RemovedDto(r.At, r.Machine)).Chunk(Batch), admin.AppendRemovedAsync,
            d => d.Machine.Ids).ConfigureAwait(false);
        var pend = await Send("danh sách chờ duyệt", pending.Select(e => new PendingDto(e.At, e.Source, e.Machine, e.Edited)).Chunk(Batch),
            admin.AddPendingAsync, d => d.Machine.Ids).ConfigureAwait(false);
        var rep = await Send("sổ sửa chữa", repairs.Chunk(1), b => admin.UpsertRepairAsync(b[0]), r => $"{r.Id} ({r.Ids})").ConfigureAwait(false);

        // 4. Dữ liệu tổng last: the backup first, then the current list, so the server keeps the old list as its backup.
        int masterCount = 0, backupCount = 0;
        if (master.Current is { } cur)
        {
            progress?.Report("Đang gửi Dữ liệu tổng…");
            if (master.Backup is { } bak)
            {
                await PutMaster(admin, bak, key).ConfigureAwait(false);
                backupCount = bak.Machines.Count;
            }
            await PutMaster(admin, cur, key).ConfigureAwait(false);
            masterCount = cur.Machines.Count;
        }

        return new DataPushReport(masterCount, backupCount, pend, ign, rem, rep, scans, logs, skipped);
    }

    // Signed here with the vault key, keeping the folder's save time.
    static Task PutMaster(ServerClient admin, MasterDb.Payload p, byte[] key)
    {
        var (json, sig) = MasterSigner.Sign(p.Machines, p.SavedAt, key);
        return admin.PutMasterAsync(new MasterBlob(json, sig));
    }

    /// <summary>At most 500 entries and about 8 MB per batch; the entries are read lazily, so memory stays bounded.</summary>
    static IEnumerable<LogUpload[]> LogBatches(IEnumerable<LogEntry> entries)
    {
        var batch = new List<LogUpload>();
        long bytes = 0;
        foreach (var e in entries)
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(e, Json.Options);
            if (batch.Count == Batch || (batch.Count > 0 && bytes + json.Length > MaxBatchBytes))
            {
                yield return batch.ToArray();
                batch.Clear();
                bytes = 0;
            }
            batch.Add(new LogUpload(Hex(json), e));
            bytes += json.Length;
        }
        if (batch.Count > 0) yield return batch.ToArray();
    }
}
