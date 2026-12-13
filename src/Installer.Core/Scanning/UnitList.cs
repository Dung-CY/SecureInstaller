using System.Globalization;
using System.Text;
using Installer.Core.Platform;

namespace Installer.Core.Scanning;

/// <summary>
/// The official unit list (Catalog.Units), kept by the admin so unit names stay consistent. Names are normalised the same
/// way as the unit typed after login (<see cref="ComputerName.NormalizeUnit"/>); comparing ignores letter case, so "ketoan"
/// is snapped to the list's "KeToan". An empty list switches every check off.
/// </summary>
public static class UnitList
{
    /// <summary>The unit's own account: its name in one word, no marks, lower case ("Lâm Thao" → "lamthao").</summary>
    public static string AccountName(string unit) => ComputerName.NormalizeUnit(unit).ToLowerInvariant();

    /// <summary>The list's spelling of <paramref name="unit"/> (case-insensitive), or null when it is not in the list.</summary>
    public static string? Match(IReadOnlyList<string>? units, string? unit)
    {
        var u = ComputerName.NormalizeUnit(unit ?? "");
        if (u.Length == 0 || units is null) return null;
        return units.FirstOrDefault(x => string.Equals(x, u, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Up to <paramref name="max"/> close names for a unit that is not in the list (typos, a missing word…).</summary>
    public static IReadOnlyList<string> Suggest(IReadOnlyList<string>? units, string? unit, int max = 3)
    {
        var u = ComputerName.NormalizeUnit(unit ?? "").ToLowerInvariant();
        if (u.Length == 0 || units is null) return Array.Empty<string>();
        var limit = Math.Max(2, u.Length / 3);
        return units.Select(x => (x, d: Distance(u, x.ToLowerInvariant()), part: x.ToLowerInvariant().Contains(u) || u.Contains(x.ToLowerInvariant())))
            .Where(t => t.part || t.d <= limit)
            .OrderBy(t => t.d).ThenBy(t => t.x, StringComparer.OrdinalIgnoreCase)
            .Take(max).Select(t => t.x).ToList();
    }

    /// <summary>Adds normalised names that are not there yet (case-insensitive); the result is sorted for display.</summary>
    public static List<string> Merge(IEnumerable<string> existing, IEnumerable<string> added)
    {
        var list = new List<string>();
        foreach (var raw in existing.Concat(added))
        {
            var u = ComputerName.NormalizeUnit(raw ?? "");
            if (u.Length > 0 && !list.Any(x => string.Equals(x, u, StringComparison.OrdinalIgnoreCase))) list.Add(u);
        }
        return list.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Units from the template CSV (column "Đơn vị", else the last column); STT and blank lines are ignored.</summary>
    public static List<string> ReadCsv(string path)
    {
        MasterStore.RequireReadable(path);
        var rows = Csv.ParseImport(path);
        if (rows.Count == 0) return new();
        var col = Csv.Col(rows[0], "Đơn vị");
        var hasHeader = col >= 0;
        if (col < 0) col = rows[0].Length - 1;
        return Merge(Array.Empty<string>(), rows.Skip(hasHeader ? 1 : 0).Select(r => Csv.Cell(r, col)));
    }

    public static void ExportCsv(string path, IEnumerable<string> units)
    {
        var sb = new StringBuilder("STT,Đơn vị\r\n");
        int n = 0;
        foreach (var u in units) sb.Append((++n).ToString(CultureInfo.InvariantCulture)).Append(',').Append(Csv.Esc(u)).Append("\r\n");
        File.WriteAllText(path, sb.ToString(), Csv.Bom);
    }

    static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
            for (int j = 1; j <= b.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return d[a.Length, b.Length];
    }
}
