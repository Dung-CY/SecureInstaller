namespace Installer.Core.Scanning;

/// <summary>Có trên hệ thống / Chưa đầy đủ thông tin / Chưa có trong hệ thống.</summary>
public enum SystemStatus { OnSystem, IncompleteInfo, NotOnSystem }

/// <summary>One machine in "Dữ liệu tổng" (the master system list). Ids holds the 3 identifiers in one cell.</summary>
public sealed record SystemMachine(string? Unit, string? Hostname, string Ids);

/// <summary>One comparison row: a scanned machine checked against the master list.</summary>
public sealed record CompareRow(int Stt, string? Unit, string? Hostname, string ScannedIds, string? SystemIds, SystemStatus Status, string? Note);

/// <summary>
/// Compares each scanned machine (from the scan history) against "Dữ liệu tổng" (the master list) and updates the master:
/// matched+complete → kept (skipped); machine missing one of the 3 ids → its matched row is replaced by the new scan
/// (the old row is returned in <see cref="Result.Removed"/>); not matched → added. Machines are keyed only by the 3
/// identifiers (BIOS serial / physical MAC / disk serial); a different unit is recorded as a note, never as a new machine.
/// </summary>
public static class MachineSystemCompare
{
    static readonly char[] Sep = { ';', ',', '|' };

    /// <summary>Uppercase with ":", "-" and spaces removed, so "FC-9D-.." and "FC:9D:.." compare equal.</summary>
    public static string Canon(string s) =>
        new string((s ?? "").Where(c => c is not (':' or '-') && !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();

    static IEnumerable<string> IdTokens(string? ids) =>
        (ids ?? "").Split(Sep, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Canon).Where(t => t.Length > 0);

    static (string? serial, List<string> macs, List<string> disks) Parts(HardwareInfo hw) =>
        (string.IsNullOrWhiteSpace(hw.BiosSerial) ? null : hw.BiosSerial.Trim(),
         ScanHistory.PhysicalMacs(hw).ToList(), ScanHistory.DiskSerials(hw).ToList());

    /// <summary>The three identifiers of a scanned machine, joined for display ("serial | mac | disk").</summary>
    public static string Display(HardwareInfo hw)
    {
        var (serial, macs, disks) = Parts(hw);
        var list = new List<string>();
        if (serial != null) list.Add(serial);
        list.AddRange(macs);
        list.AddRange(disks);
        return string.Join(" | ", list);
    }

    /// <summary>The three identifiers in their slots ("serial | macs | disks"), the form the app writes into Dữ liệu tổng.</summary>
    public static string PositionalIds(HardwareInfo hw)
    {
        var (serial, macs, disks) = Parts(hw);
        return MachineIds.Join(serial, string.Join(", ", macs), string.Join(", ", disks));
    }

    static HashSet<string> ScanTokens(HardwareInfo hw)
    {
        var (serial, macs, disks) = Parts(hw);
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (serial != null) set.Add(Canon(serial));
        foreach (var m in macs) set.Add(Canon(m));
        foreach (var d in disks) set.Add(Canon(d));
        return set;
    }

    /// <summary>Complete = has all three: a BIOS serial, at least one physical MAC and at least one disk serial.</summary>
    static bool Complete(HardwareInfo hw)
    {
        var (serial, macs, disks) = Parts(hw);
        return serial != null && macs.Count > 0 && disks.Count > 0;
    }

    /// <summary>True when two id strings share any of the 3 identifiers (so they are the same machine).</summary>
    public static bool SameMachine(string? idsA, string? idsB)
    {
        var a = IdTokens(idsA).ToHashSet(StringComparer.Ordinal);
        return a.Count > 0 && IdTokens(idsB).Any(a.Contains);
    }

    public static string StatusText(SystemStatus s) => s switch
    {
        SystemStatus.OnSystem => "Có trên hệ thống",
        SystemStatus.IncompleteInfo => "Chưa đầy đủ thông tin",
        _ => "Chưa có trong hệ thống",
    };

    public sealed record Result(IReadOnlyList<CompareRow> Report, IReadOnlyList<SystemMachine> Master, IReadOnlyList<SystemMachine> Removed);

    public static Result Run(IReadOnlyList<SystemMachine> master, IReadOnlyList<ScanHistoryItem> history)
    {
        var working = (master ?? new List<SystemMachine>()).ToList();
        var removed = new List<SystemMachine>();
        var report = new List<CompareRow>();
        var seen = new HashSet<string>(StringComparer.Ordinal);   // tokens of machines already processed
        int stt = 0;

        foreach (var h in (history ?? new List<ScanHistoryItem>()).OrderByDescending(x => x.Ts))
        {
            var hw = h.Report.Hardware;
            var toks = ScanTokens(hw);
            if (toks.Count > 0 && toks.Overlaps(seen)) continue;   // an older scan of a machine already seen
            foreach (var t in toks) seen.Add(t);

            var unit = h.Report.Unit;
            var scannedIds = Display(hw);
            var complete = Complete(hw);

            int mi = working.FindIndex(m => IdTokens(m.Ids).Any(toks.Contains));
            var match = mi >= 0 ? working[mi] : null;

            // A machine moved to another unit: the newest scan's unit wins (the old row goes to danh-sach-bi-xoa.csv).
            var moved = match != null && !string.IsNullOrWhiteSpace(match.Unit) && !string.IsNullOrWhiteSpace(unit)
                        && !string.Equals(match.Unit, unit, StringComparison.OrdinalIgnoreCase);
            string? note = moved ? $"Chuyển đơn vị: {match!.Unit} → {unit}" : null;

            SystemStatus status = !complete ? SystemStatus.IncompleteInfo
                                : match != null ? SystemStatus.OnSystem
                                : SystemStatus.NotOnSystem;

            var entry = new SystemMachine(unit, h.Hostname, PositionalIds(hw));
            switch (status)
            {
                case SystemStatus.OnSystem:
                    if (!MachineIds.Parse(working[mi].Ids).Complete)
                    {
                        // The master row (e.g. imported with only a serial) has less than this full scan: take the scan.
                        removed.Add(working[mi]);
                        working[mi] = new SystemMachine(string.IsNullOrWhiteSpace(unit) ? working[mi].Unit : unit,
                            h.Hostname ?? working[mi].Hostname, entry.Ids);
                        note = note == null ? "Bổ sung thông tin từ lần quét" : note + "; bổ sung thông tin từ lần quét";
                    }
                    else if (moved) { removed.Add(working[mi]); working[mi] = working[mi] with { Unit = unit }; }   // else leave it
                    break;
                case SystemStatus.IncompleteInfo:
                    if (mi < 0) working.Add(entry);
                    else if (working[mi] != entry) { removed.Add(working[mi]); working[mi] = entry; } // replace old with the new scan (skip if identical)
                    break;
                case SystemStatus.NotOnSystem:
                    working.Add(entry);
                    break;
            }
            report.Add(new CompareRow(++stt, unit, h.Hostname, scannedIds, match?.Ids, status, note));
        }
        return new Result(report, working, removed);
    }
}
