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
