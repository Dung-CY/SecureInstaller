using System.Text;

namespace Installer.Core.Scanning;

/// <summary>The small CSV reader/writer shared by the plain files next to the exe (du-lieu-tong.csv, so-sua-chua.csv).</summary>
internal static class Csv
{
    internal static readonly UTF8Encoding Bom = new(true);

    /// <summary>Rows of a CSV file (quoted fields, "" escapes, CRLF or LF); a missing or locked file reads as empty.</summary>
    internal static List<string[]> Parse(string path)
    {
        string text;
        // FileShare.ReadWrite: a CSV still open in Excel (which keeps a write handle) can be read.
        try { using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); using var sr = new StreamReader(fs); text = sr.ReadToEnd(); }
        catch { return new(); }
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

    /// <summary>A table the admin picked to import: the .xlsx template read directly, else a CSV. Anything else (an old .xls,
    /// a Word file, a picture…) is refused instead of being read as garbage rows.</summary>
    internal static List<string[]> ParseImport(string path)
    {
        var head = new byte[4096];
        int n;
        try { using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); n = fs.Read(head, 0, head.Length); }
        catch (IOException) { return new(); }
        var name = Path.GetFileName(path);
        if (n >= 2 && head[0] == 'P' && head[1] == 'K')
        {
            try { return Xlsx.Read(path); }
            catch (Exception ex) when (ex is InvalidDataException or System.Xml.XmlException)
            { throw new Errors.UserMessageException($"File {name} không phải bảng Excel .xlsx đọc được. Dùng file mẫu (.xlsx) hoặc lưu thành CSV rồi nhập lại."); }
        }
        if (Array.IndexOf(head, (byte)0, 0, n) >= 0)
            throw new Errors.UserMessageException($"File {name} không phải file CSV hay Excel .xlsx (file .xls cũ thì mở bằng Excel rồi lưu thành .xlsx). Không có dòng nào được nhập.");
        return Parse(path);
    }

    /// <summary>Column index by header prefix (case-insensitive), or -1.</summary>
    internal static int Col(string[] head, string name) =>
        Array.FindIndex(head, h => h.Trim().StartsWith(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>A trimmed cell; undoes the ' that <see cref="Esc"/> puts before = + - @, so values round-trip unchanged.</summary>
    internal static string Cell(string[] row, int i)
    {
        var v = i >= 0 && i < row.Length ? row[i].Trim() : "";
        return v.Length > 1 && v[0] == '\'' && v[1] is '=' or '+' or '-' or '@' ? v[1..] : v;
    }

    /// <summary>Escapes one field; a leading = + - @ gets a ' so Excel never runs it as a formula.</summary>
    internal static string Esc(string? v)
    {
        if (string.IsNullOrEmpty(v)) return "";
        if (v[0] is '=' or '+' or '-' or '@') v = "'" + v;
        if (v.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0) v = "\"" + v.Replace("\"", "\"\"") + "\"";
        return v;
    }

    /// <summary>Writes via a temp file + rename so a reader never sees half a file. Throws on failure (callers decide).</summary>
    internal static void WriteAtomic(string path, string text)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var tmp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(tmp, text, Bom);
        File.Move(tmp, full, overwrite: true);
    }
}
