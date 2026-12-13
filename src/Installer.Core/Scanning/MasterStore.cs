using Installer.Core.Platform;
using System.Globalization;
using System.Text;

namespace Installer.Core.Scanning;

/// <summary>
/// Reads/writes "Dữ liệu tổng" (du-lieu-tong.csv) and the removed-rows log (danh-sach-bi-xoa.csv), stored next to the
/// program. CSV columns: STT, Đơn vị, Tên máy, Thông tin máy tính. The import template may omit "Tên máy"; columns are
/// located by their header, so the import and master formats both read. Never throws on a missing/locked file.
/// </summary>
public static class MasterStore
{
    public const string FileName = "du-lieu-tong.csv";

    public static List<SystemMachine> Read(string path) => Read(path, out _);

    /// <summary>Rows with identifiers; <paramref name="blank"/> counts the data rows skipped for an empty "Thông tin máy tính".</summary>
    public static List<SystemMachine> Read(string path, out int blank) => FromRows(Csv.Parse(path), out blank);

    /// <summary>A file the admin picked to import: the .xlsx template or a CSV; any other file is refused (UserMessageException).</summary>
    public static List<SystemMachine> ReadImport(string path, out int blank) => FromRows(Csv.ParseImport(path), out blank);

    static List<SystemMachine> FromRows(List<string[]> rows, out int blank)
    {
        blank = 0;
        if (rows.Count == 0) return new();
        var head = rows[0];
        int unit = Csv.Col(head, "Đơn vị"), host = Csv.Col(head, "Tên máy"), ids = Csv.Col(head, "Thông tin"), maker = Csv.Col(head, "Hãng");
        if (ids < 0) ids = head.Length - 1;                // last column holds the identifiers if unlabelled
        var list = new List<SystemMachine>();
        foreach (var r in rows.Skip(1))
        {
            var id = Csv.Cell(r, ids);
            if (id.Length == 0) { if (r.Any(c => !string.IsNullOrWhiteSpace(c))) blank++; continue; }
            list.Add(new SystemMachine(unit >= 0 ? Csv.Cell(r, unit) : null, Blank(Csv.Cell(r, host)), id, Blank(Csv.Cell(r, maker))));
        }
        return list;
    }

    public static void SaveMaster(string path, IEnumerable<SystemMachine> machines)
    {
        var sb = new StringBuilder("STT,Đơn vị,Tên máy,Hãng,Thông tin máy tính\r\n");
        int n = 0;
        foreach (var m in machines)
            sb.Append(string.Join(",", new[] { (++n).ToString(CultureInfo.InvariantCulture), Csv.Esc(m.Unit), Csv.Esc(m.Hostname), Csv.Esc(m.Maker), Csv.Esc(m.Ids) })).Append("\r\n");
        try { Csv.WriteAtomic(path, sb.ToString()); } catch { }
    }

    /// <summary>The removed-rows log (danh-sach-bi-xoa.csv), oldest first; empty when missing.</summary>
    public static List<(DateTimeOffset At, SystemMachine Machine)> ReadRemoved(string path)
    {
        var rows = Csv.Parse(path);
        if (rows.Count == 0) return new();
        var head = rows[0];
        int at = Csv.Col(head, "Thời gian"), unit = Csv.Col(head, "Đơn vị"), host = Csv.Col(head, "Tên máy"),
            ids = Csv.Col(head, "Thông tin"), maker = Csv.Col(head, "Hãng");
        var list = new List<(DateTimeOffset, SystemMachine)>();
        foreach (var r in rows.Skip(1))
        {
            // Rows appended before the file had a Hãng column still line up: Hãng is always last.
            if (Csv.Cell(r, ids) is not { Length: > 0 } id) continue;
            DateTimeOffset.TryParse(Csv.Cell(r, at), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var t);
            list.Add((t, new SystemMachine(Blank(Csv.Cell(r, unit)), Blank(Csv.Cell(r, host)), id, maker >= 0 ? Blank(Csv.Cell(r, maker)) : null)));
        }
        return list;
    }

    /// <summary>
    /// Puts a removed row back into Dữ liệu tổng: it replaces the row of the same machine (returned, for the removed log)
    /// or is added again when that machine is no longer there (null).
    /// </summary>
    public static SystemMachine? Restore(List<SystemMachine> master, SystemMachine back)
    {
        var i = master.FindIndex(m => MachineSystemCompare.Compatible(m.Ids, back.Ids));
        if (i < 0) { master.Add(back); return null; }
        var displaced = master[i];
        master[i] = back;
        return displaced;
    }

    public static void AppendRemoved(string path, IEnumerable<SystemMachine> removed)
    {
        var list = removed.ToList();
        if (list.Count == 0) return;
        var sb = new StringBuilder();
        // Hãng goes last so rows appended to a file made before it existed still line up with the old header.
        if (!File.Exists(path)) sb.Append("Thời gian,Đơn vị,Tên máy,Thông tin máy tính,Hãng\r\n");
        var now = Clock.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        foreach (var m in list)
            sb.Append(string.Join(",", new[] { Csv.Esc(now), Csv.Esc(m.Unit), Csv.Esc(m.Hostname), Csv.Esc(m.Ids), Csv.Esc(m.Maker) })).Append("\r\n");
        try { Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!); File.AppendAllText(path, sb.ToString(), Csv.Bom); } catch { }
    }

    /// <summary>
    /// Right after login (any account): when this machine's Dữ liệu tổng row lacks something the login knows (unit,
    /// identifiers, maker, host name), the merged row is queued in Chờ duyệt (source "Đăng nhập") for the admin — Dữ liệu
    /// tổng itself is never written here. An unknown machine is left to the scan history (source "Quét").
    /// Returns true when a proposal was queued; never throws.
    /// </summary>
    public static bool ProposeFromLogin(IReadOnlyList<SystemMachine> master, IMachineData data, SystemMachine me) =>
        Propose(master, data.AddPending, me);

    /// <summary>The same, straight into a may-cho-duyet.csv file.</summary>
    public static bool ProposeFromLogin(IReadOnlyList<SystemMachine> master, string pendingPath, SystemMachine me) =>
        Propose(master, add => AddPending(pendingPath, add), me);

    static bool Propose(IReadOnlyList<SystemMachine> master, Action<IEnumerable<PendingEntry>> addPending, SystemMachine me)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(me.Unit) || MachineIds.Parse(me.Ids) is { Serial: "", Mac: "", Disk: "" }) return false;
            if (master.FirstOrDefault(m => MachineSystemCompare.Compatible(m.Ids, me.Ids)) is not { } row) return false;
            var (proposed, change) = MachineSystemCompare.Merge(row, me);
            if (change is null) return false;
            addPending(new[] { new PendingEntry(Clock.Now, "Đăng nhập", proposed) });
            return true;
        }
        catch (Exception) { return false; }
    }

    /// <summary>For a file the admin picked to import: Read() swallows errors, so say plainly when the file is locked
    /// (typically still open in Excel) instead of importing nothing.</summary>
    public static void RequireReadable(string path)
    {
        try { using var _ = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); }
        catch (IOException)
        {
            throw new Errors.UserMessageException($"Không đọc được file {Path.GetFileName(path)}: file đang mở ở chương trình khác (Excel?). Đóng file rồi nhập lại.");
        }
    }

    static string? Blank(string s) => string.IsNullOrWhiteSpace(s) ? null : s;

    /// <summary>Chờ duyệt rows no scan explains (imported rows, machines typed in Sổ sửa chữa); next to the exe, plain CSV.</summary>
    public const string PendingFileName = "may-cho-duyet.csv";

    public static List<PendingEntry> ReadPending(string path)
    {
        var rows = Csv.Parse(path);
        if (rows.Count == 0) return new();
        var h = rows[0];
        int at = Csv.Col(h, "Thời gian"), src = Csv.Col(h, "Nguồn"), unit = Csv.Col(h, "Đơn vị"), host = Csv.Col(h, "Tên máy"),
            maker = Csv.Col(h, "Hãng"), ids = Csv.Col(h, "Thông tin"), edited = Csv.Col(h, "Đã sửa");
        var list = new List<PendingEntry>();
        foreach (var r in rows.Skip(1))
            if (Csv.Cell(r, ids) is { Length: > 0 } id)
                list.Add(new PendingEntry(DateTimeOffset.TryParse(Csv.Cell(r, at), CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : default,
                    Csv.Cell(r, src), new SystemMachine(Blank(Csv.Cell(r, unit)), Blank(Csv.Cell(r, host)), id, Blank(Csv.Cell(r, maker))),
                    Csv.Cell(r, edited) == "1"));
        return list;
    }

    /// <summary>Adds rows to the queue; a machine already waiting is replaced by the newer row. Throws when it cannot write.</summary>
    public static void AddPending(string path, IEnumerable<PendingEntry> add)
    {
        SavePending(path, MergePending(ReadPending(path), add));
    }

    /// <summary>The queue after adding rows: a compatible machine already waiting is replaced by the newer row.</summary>
    public static List<PendingEntry> MergePending(List<PendingEntry> all, IEnumerable<PendingEntry> add)
    {
        foreach (var e in add)
        {
            all.RemoveAll(x => MachineSystemCompare.Compatible(x.Machine.Ids, e.Machine.Ids));
            all.Add(e);
        }
        return all;
    }

    /// <summary>Drops every queue entry compatible with one of <paramref name="ids"/>; returns how many went.</summary>
    public static int RemoveCompatible(List<PendingEntry> all, IEnumerable<string> ids)
    {
        var drop = ids.ToList();
        return all.RemoveAll(x => drop.Any(d => MachineSystemCompare.Compatible(x.Machine.Ids, d)));
    }

    public static void RemovePending(string path, IEnumerable<string> ids)
    {
        var all = ReadPending(path);
        if (RemoveCompatible(all, ids) > 0) SavePending(path, all);
    }

    static void SavePending(string path, IEnumerable<PendingEntry> all)
    {
        var sb = new StringBuilder("Thời gian,Nguồn,Đơn vị,Tên máy,Hãng,Thông tin máy tính,Đã sửa\r\n");
        foreach (var e in all)
            sb.Append(string.Join(",", new[] { Csv.Esc(e.At.ToString("o", CultureInfo.InvariantCulture)), Csv.Esc(e.Source), Csv.Esc(e.Machine.Unit),
                Csv.Esc(e.Machine.Hostname), Csv.Esc(e.Machine.Maker), Csv.Esc(e.Machine.Ids), e.Edited ? "1" : "" })).Append("\r\n");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        Csv.WriteAtomic(path, sb.ToString());
    }

    /// <summary>Machines the admin dropped from the approval queue (next to the exe, plain CSV).</summary>
    public const string IgnoredFileName = "may-bo-qua.csv";

    public static List<(string Ids, DateTimeOffset At)> ReadIgnored(string path)
    {
        var rows = Csv.Parse(path);
        if (rows.Count == 0) return new();
        int at = Csv.Col(rows[0], "Thời gian"), ids = Csv.Col(rows[0], "Thông tin");
        var list = new List<(string, DateTimeOffset)>();
        foreach (var r in rows.Skip(1))
            if (Csv.Cell(r, ids) is { Length: > 0 } id && DateTimeOffset.TryParse(Csv.Cell(r, at), CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
                list.Add((id, t));
        return list;
    }

    public static void AppendIgnored(string path, IEnumerable<string> ids, DateTimeOffset at)
    {
        var sb = new StringBuilder();
        if (!File.Exists(path)) sb.Append("Thời gian,Thông tin máy tính\r\n");
        foreach (var id in ids) sb.Append(Csv.Esc(at.ToString("o", CultureInfo.InvariantCulture))).Append(',').Append(Csv.Esc(id)).Append("\r\n");
        try { Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!); File.AppendAllText(path, sb.ToString(), Csv.Bom); } catch { }
    }

    /// <summary>Dropped, and not scanned again since: a newer scan puts the machine back in the queue.</summary>
    public static bool IsIgnored(IEnumerable<(string Ids, DateTimeOffset At)> ignored, string ids, DateTimeOffset scannedAt) =>
        ignored.Any(x => x.At >= scannedAt && MachineSystemCompare.Compatible(x.Ids, ids));
}
