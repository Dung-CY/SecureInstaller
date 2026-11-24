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
        int unit = Csv.Col(head, "Đơn vị"), host = Csv.Col(head, "Tên máy"), ids = Csv.Col(head, "Thông tin");
        if (ids < 0) ids = head.Length - 1;                // last column holds the identifiers if unlabelled
        var list = new List<SystemMachine>();
        foreach (var r in rows.Skip(1))
        {
            var id = Csv.Cell(r, ids);
            if (id.Length == 0) { if (r.Any(c => !string.IsNullOrWhiteSpace(c))) blank++; continue; }
            list.Add(new SystemMachine(unit >= 0 ? Csv.Cell(r, unit) : null, Blank(Csv.Cell(r, host)), id));
        }
        return list;
    }

    public static void SaveMaster(string path, IEnumerable<SystemMachine> machines)
    {
        var sb = new StringBuilder("STT,Đơn vị,Tên máy,Thông tin máy tính\r\n");
        int n = 0;
        foreach (var m in machines)
            sb.Append(string.Join(",", new[] { (++n).ToString(CultureInfo.InvariantCulture), Csv.Esc(m.Unit), Csv.Esc(m.Hostname), Csv.Esc(m.Ids) })).Append("\r\n");
        try { Csv.WriteAtomic(path, sb.ToString()); } catch { }
    }

    public static void AppendRemoved(string path, IEnumerable<SystemMachine> removed)
    {
        var list = removed.ToList();
        if (list.Count == 0) return;
        var sb = new StringBuilder();
        if (!File.Exists(path)) sb.Append("Thời gian,Đơn vị,Tên máy,Thông tin máy tính\r\n");
        var now = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        foreach (var m in list)
            sb.Append(string.Join(",", new[] { Csv.Esc(now), Csv.Esc(m.Unit), Csv.Esc(m.Hostname), Csv.Esc(m.Ids) })).Append("\r\n");
        try { Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!); File.AppendAllText(path, sb.ToString(), Csv.Bom); } catch { }
    }

    /// <summary>
    /// Right after login (any account): puts this machine into Dữ liệu tổng when it is not there yet, or gives its row the
    /// unit when that row has none, or the full identifiers when that row has fewer (old row to danh-sach-bi-xoa.csv).
    /// The unit of a machine already filed under one is left to the admin compare (unit-move rule).
    /// Returns true when the file changed; never throws.
    /// </summary>
    public static bool Ensure(string path, SystemMachine me)
    {
        if (string.IsNullOrWhiteSpace(me.Unit) || MachineIds.Parse(me.Ids) is { Serial: "", Mac: "", Disk: "" }) return false;
        var all = Read(path);
        var i = all.FindIndex(m => MachineSystemCompare.SameMachine(m.Ids, me.Ids));
        if (i < 0) all.Add(me);
        else
        {
            var row = all[i];
            var fill = !MachineIds.Parse(row.Ids).Complete && MachineIds.Parse(me.Ids).Complete;   // this machine knows all 3 ids
            if (!fill && !string.IsNullOrWhiteSpace(row.Unit)) return false;
            all[i] = new SystemMachine(string.IsNullOrWhiteSpace(row.Unit) ? me.Unit : row.Unit,
                fill ? me.Hostname ?? row.Hostname : row.Hostname ?? me.Hostname, fill ? me.Ids : row.Ids);
            if (fill) AppendRemoved(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "danh-sach-bi-xoa.csv"), new[] { row });
        }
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
}
