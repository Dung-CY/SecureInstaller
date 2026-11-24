using System.Globalization;
using System.Text;

namespace Installer.Core.Scanning;

/// <summary>One repair of one machine. Returned is null while the machine is still being repaired. Receiver: the account
/// that took the machine in; PickedUpBy: whoever came to take it back (anyone, e.g. someone from the unit).</summary>
public sealed record RepairRecord(string Id, string? Unit, string? Hostname, string Ids, DateTime Received, string Receiver,
    string Reason, string? Repairer, string? Phone, string? Note, DateTime? Returned, string? PickedUpBy = null, string? Maker = null)
{
    public const int OverDays = 3;
    public bool Done => Returned is not null;
    /// <summary>Whole days from receiving to returning (or to today while still open).</summary>
    public int Days(DateTime today) => Math.Max(0, ((Returned ?? today).Date - Received.Date).Days);
    /// <summary>Took (or is taking) more than 3 days: shown highlighted.</summary>
    public bool IsOver(DateTime today) => Days(today) > OverDays;
}

/// <summary>
/// "Sổ sửa chữa" (so-sua-chua.csv next to the exe, plain CSV so it opens in Excel; central when run from the server share).
/// Every change re-reads the file and merges by record id before writing, so several machines can save; two saves in the
/// very same instant can still lose one of them.
/// </summary>
public static class RepairStore
{
    public const string FileName = "so-sua-chua.csv";
    const string Header = "Mã,Đơn vị,Tên máy,Thông tin máy tính,Ngày nhận,Người tiếp nhận,Lý do sửa chữa,Người sửa chữa,Số điện thoại,Chú thích,Ngày trả,Người nhận máy,Hãng";
    const string DateFmt = "yyyy-MM-dd";

    public static List<RepairRecord> Read(string path)
    {
        var rows = Csv.Parse(path);
        if (rows.Count == 0) return new();
        var h = rows[0];
        int id = Csv.Col(h, "Mã"), unit = Csv.Col(h, "Đơn vị"), host = Csv.Col(h, "Tên máy"), ids = Csv.Col(h, "Thông tin"),
            recv = Csv.Col(h, "Ngày nhận"), who = Csv.Col(h, "Người tiếp nhận"), reason = Csv.Col(h, "Lý do"),
            by = Csv.Col(h, "Người sửa"), phone = Csv.Col(h, "Số điện thoại"), note = Csv.Col(h, "Chú thích"), ret = Csv.Col(h, "Ngày trả"),
            pick = Csv.Col(h, "Người nhận máy"), maker = Csv.Col(h, "Hãng");
        var list = new List<RepairRecord>();
        foreach (var r in rows.Skip(1))
        {
            if (Csv.Cell(r, id) is not { Length: > 0 } key || Date(Csv.Cell(r, recv)) is not { } received) continue;
            list.Add(new RepairRecord(key, Opt(Csv.Cell(r, unit)), Opt(Csv.Cell(r, host)), Csv.Cell(r, ids), received,
                Csv.Cell(r, who), Csv.Cell(r, reason), Opt(Csv.Cell(r, by)), Opt(Csv.Cell(r, phone)), Opt(Csv.Cell(r, note)),
                Date(Csv.Cell(r, ret)), Opt(Csv.Cell(r, pick)), Opt(Csv.Cell(r, maker))));
        }
        return list;
    }

    /// <summary>Adds or replaces (by Id) one record in the latest file. Throws when the file cannot be written.</summary>
    public static List<RepairRecord> Upsert(string path, RepairRecord rec)
    {
        var all = Read(path);
        var i = all.FindIndex(x => x.Id == rec.Id);
        if (i >= 0) all[i] = rec; else all.Add(rec);
        Save(path, all);
        return all;
    }

    public static List<RepairRecord> Delete(string path, string id)
    {
        var all = Read(path);
        all.RemoveAll(x => x.Id == id);
        Save(path, all);
        return all;
    }

    static void Save(string path, IEnumerable<RepairRecord> all)
    {
        var sb = new StringBuilder(Header).Append("\r\n");
        foreach (var x in all.OrderBy(x => x.Received).ThenBy(x => x.Id, StringComparer.Ordinal))
            sb.Append(string.Join(",", new[]
            {
                Csv.Esc(x.Id), Csv.Esc(x.Unit), Csv.Esc(x.Hostname), Csv.Esc(x.Ids), x.Received.ToString(DateFmt, CultureInfo.InvariantCulture),
                Csv.Esc(x.Receiver), Csv.Esc(x.Reason), Csv.Esc(x.Repairer), Csv.Esc(x.Phone), Csv.Esc(x.Note),
                x.Returned?.ToString(DateFmt, CultureInfo.InvariantCulture) ?? "", Csv.Esc(x.PickedUpBy), Csv.Esc(x.Maker),
            })).Append("\r\n");
        Csv.WriteAtomic(path, sb.ToString());
    }

    /// <summary>The report a user exports: one row per repair with the three identifiers split, days taken and status.</summary>
    public static void Export(string path, IEnumerable<RepairRecord> records, DateTime today)
    {
        var sb = new StringBuilder("STT,Đơn vị,Tên máy,Hãng,Seri máy,MAC vật lý,Seri ổ cứng,Lý do sửa chữa,Người tiếp nhận,Người sửa chữa,Số điện thoại,Chú thích,Ngày nhận,Ngày trả,Người nhận máy,Số ngày,Trạng thái\r\n");
        int n = 0;
        foreach (var x in records)
        {
            var p = MachineIds.Parse(x.Ids);
            sb.Append(string.Join(",", new[]
            {
                (++n).ToString(CultureInfo.InvariantCulture), Csv.Esc(x.Unit), Csv.Esc(x.Hostname), Csv.Esc(x.Maker), Csv.Esc(p.Serial), Csv.Esc(p.Mac), Csv.Esc(p.Disk),
                Csv.Esc(x.Reason), Csv.Esc(x.Receiver), Csv.Esc(x.Repairer), Csv.Esc(x.Phone), Csv.Esc(x.Note),
                x.Received.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture), x.Returned?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "",
                Csv.Esc(x.PickedUpBy), x.Days(today).ToString(CultureInfo.InvariantCulture), Csv.Esc(x.Done ? "Đã xong" : "Đang sửa"),
            })).Append("\r\n");
        }
        File.WriteAllText(path, sb.ToString(), Csv.Bom);
    }

    static string? Opt(string s) => s.Length == 0 ? null : s;
    static DateTime? Date(string s) =>
        DateTime.TryParseExact(s, DateFmt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
}
