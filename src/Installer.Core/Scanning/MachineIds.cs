using System.Text.RegularExpressions;

namespace Installer.Core.Scanning;

/// <summary>The three identifiers of one machine, split for display.</summary>
public sealed record MachineIdParts(string Serial, string Mac, string Disk)
{
    public bool Complete => Serial.Length > 0 && Mac.Length > 0 && Disk.Length > 0;
}

/// <summary>
/// "Thông tin máy tính" is one cell holding up to three identifiers. Entries the app writes are positional
/// ("serial | mac | disk", empty slots allowed). Hand-typed imports may use any order and separator, so MAC
/// addresses are recognised by their shape and the remaining values keep their position (serial before disk).
/// </summary>
public static class MachineIds
{
    static readonly Regex Mac = new(@"^[0-9A-Fa-f]{2}([:-]?[0-9A-Fa-f]{2}){5}\z", RegexOptions.Compiled);
    static readonly char[] Sub = { ',', ';' };

    public static string Join(string? serial, string? mac, string? disk) =>
        $"{serial?.Trim()} | {mac?.Trim()} | {disk?.Trim()}".Trim();

    static bool IsMacPart(string part)
    {
        var t = part.Split(Sub, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return t.Length > 0 && t.All(x => Mac.IsMatch(x));
    }

    public static MachineIdParts Parse(string? ids)
    {
        var raw = ids ?? "";
        var parts = raw.Split('|').Select(p => p.Trim()).ToList();
        if (parts.Count != 3)   // not positional: split every separator
            parts = raw.Split(new[] { '|', ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var mac = string.Join(", ", parts.Where(p => p.Length > 0 && IsMacPart(p)));
        var others = parts.Select((p, i) => (p, i)).Where(x => x.p.Length > 0 && !IsMacPart(x.p)).ToList();
        // Positional: the serial is the first non-MAC value in slot 0 or 1 (slot 1 only when a MAC sits in slot 0);
        // free order: the first non-MAC value. Every other non-MAC value is a disk serial.
        var s = parts.Count == 3 ? others.FindIndex(x => x.i < 2) : (others.Count > 0 ? 0 : -1);
        var serial = s >= 0 ? others[s].p : "";
        var disk = string.Join(", ", others.Where((_, k) => k != s).Select(x => x.p));
        return new MachineIdParts(serial, mac, disk);
    }

    /// <summary>
    /// Machines matching a free-text query: unit or host name containing it, or any identifier containing it once both
    /// are canonicalised (so "fc-9d-05", "FC:9D:05" and "fc9d05" all find FC-9D-05-25-A9-CB).
    /// </summary>
    public static List<SystemMachine> Search(IEnumerable<SystemMachine> master, string? query, int max = 50)
    {
        var q = (query ?? "").Trim();
        if (q.Length == 0) return new();
        var cq = MachineSystemCompare.Canon(q);
        bool Has(string? s) => !string.IsNullOrEmpty(s) && s.Contains(q, StringComparison.OrdinalIgnoreCase);
        return master.Where(m => Has(m.Unit) || Has(m.Hostname)
                || (cq.Length >= 2 && MachineSystemCompare.Canon(m.Ids).Contains(cq, StringComparison.Ordinal)))
            .Take(max).ToList();
    }
}
