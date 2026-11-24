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
    public static List<SystemMachine> Read(string path, out int blank)
    {
        blank = 0;
        var rows = Csv.Parse(path);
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

    public static void AppendRemoved(string path, IEnumerable<SystemMachine> removed)
    {
        var list = removed.ToList();
        if (list.Count == 0) return;
        var sb = new StringBuilder();
        // Hãng goes last so rows appended to a file made before it existed still line up with the old header.
        if (!File.Exists(path)) sb.Append("Thời gian,Đơn vị,Tên máy,Thông tin máy tính,Hãng\r\n");
        var now = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        foreach (var m in list)
            sb.Append(string.Join(",", new[] { Csv.Esc(now), Csv.Esc(m.Unit), Csv.Esc(m.Hostname), Csv.Esc(m.Ids), Csv.Esc(m.Maker) })).Append("\r\n");
        try { Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!); File.AppendAllText(path, sb.ToString(), Csv.Bom); } catch { }
    }

    /// <summary>
    /// Right after login (any account): gives this machine's row the unit when that row has none, the maker when it has
    /// none, or the full identifiers when that row has fewer (old row to danh-sach-bi-xoa.csv). A machine not in Dữ liệu
    /// tổng is never added here: it waits for the admin's approval (Danh sách máy › Chờ duyệt).
    /// The unit of a machine already filed under one is left to the admin compare (unit-move rule).
    /// Returns true when the file changed; never throws.
    /// </summary>
    public static bool Ensure(string path, SystemMachine me)
    {
        if (string.IsNullOrWhiteSpace(me.Unit) || MachineIds.Parse(me.Ids) is { Serial: "", Mac: "", Disk: "" }) return false;
        var all = Read(path);
        var i = all.FindIndex(m => MachineSystemCompare.SameMachine(m.Ids, me.Ids));
        if (i < 0) return false;
        var row = all[i];
        var fill = !MachineIds.Parse(row.Ids).Complete && MachineIds.Parse(me.Ids).Complete;   // this machine knows all 3 ids
        var maker = string.IsNullOrWhiteSpace(row.Maker) && !string.IsNullOrWhiteSpace(me.Maker);
        if (!fill && !maker && !string.IsNullOrWhiteSpace(row.Unit)) return false;
        all[i] = new SystemMachine(string.IsNullOrWhiteSpace(row.Unit) ? me.Unit : row.Unit,
            fill ? me.Hostname ?? row.Hostname : row.Hostname ?? me.Hostname, fill ? me.Ids : row.Ids, maker ? me.Maker : row.Maker);
        if (fill) AppendRemoved(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "danh-sach-bi-xoa.csv"), new[] { row });
        SaveMaster(path, all);
        return true;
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
            maker = Csv.Col(h, "Hãng"), ids = Csv.Col(h, "Thông tin");
        var list = new List<PendingEntry>();
        foreach (var r in rows.Skip(1))
            if (Csv.Cell(r, ids) is { Length: > 0 } id)
                list.Add(new PendingEntry(DateTimeOffset.TryParse(Csv.Cell(r, at), CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : default,
                    Csv.Cell(r, src), new SystemMachine(Blank(Csv.Cell(r, unit)), Blank(Csv.Cell(r, host)), id, Blank(Csv.Cell(r, maker)))));
        return list;
    }

    /// <summary>Adds rows to the queue; a machine already waiting is replaced by the newer row. Throws when it cannot write.</summary>
    public static void AddPending(string path, IEnumerable<PendingEntry> add)
    {
        var all = ReadPending(path);
        foreach (var e in add)
        {
            all.RemoveAll(x => MachineSystemCompare.SameMachine(x.Machine.Ids, e.Machine.Ids));
            all.Add(e);
        }
        SavePending(path, all);
    }

    public static void RemovePending(string path, IEnumerable<string> ids)
    {
        var drop = ids.ToList();
        var all = ReadPending(path);
        if (all.RemoveAll(x => drop.Any(d => MachineSystemCompare.SameMachine(x.Machine.Ids, d))) > 0) SavePending(path, all);
    }

    static void SavePending(string path, IEnumerable<PendingEntry> all)
    {
        var sb = new StringBuilder("Thời gian,Nguồn,Đơn vị,Tên máy,Hãng,Thông tin máy tính\r\n");
        foreach (var e in all)
            sb.Append(string.Join(",", new[] { Csv.Esc(e.At.ToString("o", CultureInfo.InvariantCulture)), Csv.Esc(e.Source), Csv.Esc(e.Machine.Unit),
                Csv.Esc(e.Machine.Hostname), Csv.Esc(e.Machine.Maker), Csv.Esc(e.Machine.Ids) })).Append("\r\n");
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
        ignored.Any(x => x.At >= scannedAt && MachineSystemCompare.SameMachine(x.Ids, ids));
}
