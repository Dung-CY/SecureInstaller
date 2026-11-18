namespace Installer.Core.Scanning;

/// <summary>One row of the "Danh sách máy" report: an imported machine and whether a scan has matched it.</summary>
public sealed record MachineRow(string Ids, bool Scanned, string? Hostname, string? Unit, DateTimeOffset? ScannedAt);

/// <summary>
/// Cross-references an imported list of known machines against the scan history. Each imported line holds a machine's
/// identifiers (serial / physical MAC / disk serial, any separator, any order, some may be missing); a line is "scanned"
/// when any identifier matches any scan's BIOS/mainboard serial, physical MAC or disk serial.
/// </summary>
public static class MachineListReport
{
    static readonly char[] Separators = { ';', ',', '|' };

    /// <summary>Uppercase with ":", "-" and spaces removed, so "FC-9D-..." and "FC:9D:..." (and dashed serials) compare equal.</summary>
    public static string Canon(string s) =>
        new string((s ?? "").Where(c => c is not (':' or '-') && !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();

    static IEnumerable<string> Tokens(string line) =>
        (line ?? "").Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Canon).Where(t => t.Length > 0);

    static IEnumerable<string> ScanIds(ScanHistoryItem s)
    {
        var hw = s.Report.Hardware;
        if (!string.IsNullOrWhiteSpace(hw.BiosSerial)) yield return Canon(hw.BiosSerial);
        foreach (var m in ScanHistory.PhysicalMacs(hw)) yield return Canon(m);
        foreach (var d in ScanHistory.DiskSerials(hw)) yield return Canon(d);
    }

    public static IReadOnlyList<MachineRow> Build(IEnumerable<string> lines, IReadOnlyList<ScanHistoryItem> history)
    {
        // canonical id -> the most recent scan that reported it
        var byId = new Dictionary<string, ScanHistoryItem>(StringComparer.Ordinal);
        foreach (var s in history.OrderByDescending(h => h.Ts))   // newest first; first write wins
            foreach (var id in ScanIds(s))
                if (id.Length > 0 && !byId.ContainsKey(id)) byId[id] = s;

        var rows = new List<MachineRow>();
        foreach (var line in (lines ?? Enumerable.Empty<string>()).Select(l => l?.Trim() ?? "").Where(l => l.Length > 0))
        {
            ScanHistoryItem? best = null;
            foreach (var t in Tokens(line))
                if (byId.TryGetValue(t, out var s) && (best is null || s.Ts > best.Ts)) best = s;
            rows.Add(best is null
                ? new MachineRow(line, false, null, null, null)
                : new MachineRow(line, true, best.Hostname, best.Report.Unit, best.Ts));
        }
        return rows;
    }
}
