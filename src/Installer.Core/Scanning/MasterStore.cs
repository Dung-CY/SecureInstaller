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
    static readonly UTF8Encoding Bom = new(true);

    public static List<SystemMachine> Read(string path)
    {
        var rows = ParseCsv(path);
        if (rows.Count == 0) return new();
        var head = rows[0];
        int Col(string name) => Array.FindIndex(head, h => h.Trim().StartsWith(name, StringComparison.OrdinalIgnoreCase));
        int unit = Col("Đơn vị"), host = Col("Tên máy"), ids = Col("Thông tin");
        if (ids < 0) ids = head.Length - 1;                // last column holds the identifiers if unlabelled
        var list = new List<SystemMachine>();
        foreach (var r in rows.Skip(1))
        {
            var id = ids >= 0 && ids < r.Length ? r[ids].Trim() : "";
            if (id.Length == 0) continue;
            list.Add(new SystemMachine(
                unit >= 0 && unit < r.Length ? r[unit].Trim() : null,
                host >= 0 && host < r.Length ? Blank(r[host]) : null, id));
        }
        return list;
    }

    public static void SaveMaster(string path, IEnumerable<SystemMachine> machines)
    {
        var sb = new StringBuilder("STT,Đơn vị,Tên máy,Thông tin máy tính\r\n");
        int n = 0;
        foreach (var m in machines)
            sb.Append(string.Join(",", new[] { (++n).ToString(CultureInfo.InvariantCulture), S(m.Unit), S(m.Hostname), S(m.Ids) })).Append("\r\n");
        WriteAtomic(path, sb.ToString());
    }

    public static void AppendRemoved(string path, IEnumerable<SystemMachine> removed)
    {
        var list = removed.ToList();
        if (list.Count == 0) return;
        var sb = new StringBuilder();
        if (!File.Exists(path)) sb.Append("Thời gian,Đơn vị,Tên máy,Thông tin máy tính\r\n");
        var now = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        foreach (var m in list)
            sb.Append(string.Join(",", new[] { S(now), S(m.Unit), S(m.Hostname), S(m.Ids) })).Append("\r\n");
        try { Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!); File.AppendAllText(path, sb.ToString(), Bom); } catch { }
    }

    static string? Blank(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    static void WriteAtomic(string path, string text)
    {
        try
        {
            var full = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            var tmp = full + ".tmp";
            File.WriteAllText(tmp, text, Bom);
            File.Move(tmp, full, overwrite: true);
        }
        catch { }
    }

    static List<string[]> ParseCsv(string path)
    {
        string text;
        try { text = File.ReadAllText(path); } catch { return new(); }
        var rows = new List<string[]>();
        var fields = new List<string>();
        var cur = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (quoted)
            {
                if (c == '"') { if (i + 1 < text.Length && text[i + 1] == '"') { cur.Append('"'); i++; } else quoted = false; }
                else cur.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { fields.Add(cur.ToString()); cur.Clear(); }
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                fields.Add(cur.ToString()); cur.Clear();
                if (fields.Any(f => f.Length > 0)) rows.Add(fields.ToArray());
                fields.Clear();
            }
            else cur.Append(c);
        }
        fields.Add(cur.ToString());
        if (fields.Any(f => f.Length > 0)) rows.Add(fields.ToArray());
        return rows;
    }

    static string S(string? v)
    {
        if (string.IsNullOrEmpty(v)) return "";
        if (v[0] is '=' or '+' or '-' or '@') v = "'" + v;
        if (v.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0) v = "\"" + v.Replace("\"", "\"\"") + "\"";
        return v;
    }
}
