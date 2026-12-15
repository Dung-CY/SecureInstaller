namespace Installer.App.ViewModels;

/// <summary>A unit of the list on screen and how many of its rows belong to it.</summary>
public sealed record UnitCount(string Name, int Count);

/// <summary>The typed unit filter every list shares: empty (or "Tất cả đơn vị") = every unit; a unit of the list = that unit;
/// anything else = the units containing the text, case and Vietnamese marks ignored.</summary>
public static class UnitPick
{
    /// <param name="blank">Name offered for the rows without a unit (first in the list); null leaves them out.</param>
    public static List<UnitCount> Count(IEnumerable<string?> units, string? blank = null)
    {
        var all = units.Select(u => u?.Trim() ?? "").ToList();
        var list = all.Where(u => u.Length > 0).GroupBy(u => u, StringComparer.OrdinalIgnoreCase)
            .Select(g => new UnitCount(g.Key, g.Count())).OrderBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (blank != null && all.Count(u => u.Length == 0) is var n and > 0) list.Insert(0, new UnitCount(blank, n));
        return list;
    }

    public static bool Shown(string? filter, string? unit, IReadOnlyList<UnitCount> units)
    {
        var q = filter?.Trim() ?? "";
        if (q.Length == 0 || q == MachinesViewModel.AllUnitsText) return true;
        if (q == MasterDataViewModel.NoUnitText) return string.IsNullOrWhiteSpace(unit);
        return units.Any(u => string.Equals(u.Name, q, StringComparison.OrdinalIgnoreCase))
            ? string.Equals(unit?.Trim(), q, StringComparison.OrdinalIgnoreCase) : MachinesViewModel.Has(unit, q);
    }
}
