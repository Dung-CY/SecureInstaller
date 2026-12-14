namespace Installer.Core.Scanning;

/// <summary>Có trên hệ thống / Chưa đầy đủ thông tin / Chưa có trong hệ thống.</summary>
public enum SystemStatus { OnSystem, IncompleteInfo, NotOnSystem }

/// <summary>One machine in "Dữ liệu tổng" (the master system list). Ids holds the 3 identifiers in one cell.</summary>
public sealed record SystemMachine(string? Unit, string? Hostname, string Ids, string? Maker = null);

/// <summary>A scan waiting for the admin's approval: a machine not in Dữ liệu tổng yet, one filed under another unit
/// (FromUnit), or one the scan knows more about (Change, e.g. "+ MAC, + Hãng"; Machine then holds the merged row).</summary>
/// Note: a new machine sharing some identifiers with another one (e.g. "Trùng seri máy với KeToan · PC-A").
public sealed record PendingScan(SystemMachine Machine, DateTimeOffset Ts, string? FromUnit = null, string? Change = null, string? Note = null);

/// <summary>A machine waiting in Chờ duyệt that no scan explains: an imported row or one typed in Sổ sửa chữa.</summary>
/// <summary>Edited: an admin corrected the machine's details in Duyệt máy (shown as "đã sửa").</summary>
public sealed record PendingEntry(DateTimeOffset At, string Source, SystemMachine Machine, bool Edited = false);

/// <summary>One comparison row: a scanned machine checked against the master list.</summary>
public sealed record CompareRow(int Stt, string? Unit, string? Hostname, string ScannedIds, string? SystemIds, SystemStatus Status, string? Note,
    string? Maker = null)
{
    /// <summary>The identifiers in their slots, for matching (<see cref="ScannedIds"/> is for display).</summary>
    public string? Ids { get; init; }
    /// <summary>The scan this row comes from; null for a machine of Dữ liệu tổng that was never scanned.</summary>
    public DateTimeOffset? Scanned { get; init; }
}

/// <summary>
/// Compares each scanned machine (from the scan history) against "Dữ liệu tổng" (the master list) without changing it:
/// a machine not in it, one scanned under another unit, or one the scan knows more about is returned in
/// <see cref="Result.New"/> to wait for the admin's approval. Machines are keyed only by the 3 identifiers
/// (BIOS serial / physical MAC / disk serial); a different unit is never a new machine.
/// </summary>
public static class MachineSystemCompare
{
    static readonly char[] Sep = { ';', ',', '|' };

    /// <summary>Uppercase with ":", "-" and spaces removed, so "FC-9D-.." and "FC:9D:.." compare equal.</summary>
    public static string Canon(string s) =>
        new string((s ?? "").Where(c => c is not (':' or '-') && !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();

    /// <summary>The canonical identifier tokens of an id string (what <see cref="MachineIndex"/> indexes).</summary>
    public static IEnumerable<string> Tokens(string? ids) => IdTokens(ids);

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

    /// <summary>The short brand people use ("Dell Inc." → Dell, "Hewlett-Packard" → HP); unknown names are kept as read.</summary>
    public static string? Maker(string? raw)
    {
        var m = raw?.Trim();
        if (string.IsNullOrEmpty(m) || m.StartsWith("To be filled", StringComparison.OrdinalIgnoreCase)
            || m.Equals("System manufacturer", StringComparison.OrdinalIgnoreCase)) return null;
        foreach (var (prefix, brand) in Brands)
            if (m.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return brand;
        return m;
    }

    /// <summary>
    /// Brand and model as one name, the way people say it: "Dell OptiPlex 5080". A model that already starts with the
    /// brand is not doubled ("HP ProDesk…"); filler values ("System Product Name", "To be filled by O.E.M.") are dropped.
    /// </summary>
    public static string? Maker(string? manufacturer, string? model)
    {
        var brand = Maker(manufacturer);
        var m = model?.Trim();
        if (string.IsNullOrEmpty(m) || Filler.Any(f => m.StartsWith(f, StringComparison.OrdinalIgnoreCase))) return brand;
        if (brand is null) return m;
        return m.StartsWith(brand, StringComparison.OrdinalIgnoreCase) ? m : brand + " " + m;
    }

    static readonly string[] Filler = { "System Product Name", "To be filled", "Default string", "All Series", "Not Applicable", "System Name", "x.x" };

    static readonly (string, string)[] Brands =
    {
        ("Dell", "Dell"), ("Hewlett", "HP"), ("HP", "HP"), ("Lenovo", "Lenovo"), ("ASUS", "ASUS"), ("Acer", "Acer"),
        ("Micro-Star", "MSI"), ("MSI", "MSI"), ("Gigabyte", "Gigabyte"), ("Samsung", "Samsung"), ("Microsoft", "Microsoft"),
        ("Apple", "Apple"), ("Fujitsu", "Fujitsu"), ("Toshiba", "Toshiba"), ("Intel", "Intel"),
    };

    /// <summary>True when two id strings share any of the 3 identifiers (so they are the same machine).</summary>
    public static bool SameMachine(string? idsA, string? idsB)
    {
        var a = IdTokens(idsA).ToHashSet(StringComparer.Ordinal);
        return a.Count > 0 && IdTokens(idsB).Any(a.Contains);
    }

    /// <summary>
    /// Same machine: they share an identifier and no slot (serial / MAC / disk) holds different values on both sides.
    /// Cloned boards often share one BIOS serial, so a shared serial with a different MAC or disk is another machine.
    /// </summary>
    /// <summary>Machines of Dữ liệu tổng already named <paramref name="name"/> (case-insensitive), other than this machine
    /// (<paramref name="selfIds"/>, may be null before the first scan): a rename to that name would make two machines share it.</summary>
    public static List<SystemMachine> NameTakenBy(IEnumerable<SystemMachine> master, string name, string? selfIds)
    {
        name = name.Trim();
        if (name.Length == 0) return new();
        return master.Where(m => string.Equals(m.Hostname?.Trim(), name, StringComparison.OrdinalIgnoreCase)
            && !(selfIds is { Length: > 0 } && Compatible(m.Ids, selfIds))).ToList();
    }

    public static bool Compatible(string? idsA, string? idsB) => SameMachine(idsA, idsB) && Clashes(idsA, idsB).Count == 0;

    /// <summary>The slots filled on both sides with nothing in common.</summary>
    static List<string> Clashes(string? idsA, string? idsB)
    {
        var a = MachineIds.Parse(idsA); var b = MachineIds.Parse(idsB);
        var list = new List<string>();
        void Check(string x, string y, string name)
        {
            var tx = IdTokens(x).ToHashSet(StringComparer.Ordinal);
            if (tx.Count > 0 && IdTokens(y).ToList() is { Count: > 0 } ty && !ty.Any(tx.Contains)) list.Add(name);
        }
        Check(a.Serial, b.Serial, "seri máy"); Check(a.Mac, b.Mac, "MAC"); Check(a.Disk, b.Disk, "seri ổ");
        return list;
    }

    /// <summary>Which slots two machines share ("seri máy", "MAC", "seri ổ").</summary>
    static List<string> Shared(string? idsA, string? idsB)
    {
        var a = MachineIds.Parse(idsA); var b = MachineIds.Parse(idsB);
        var list = new List<string>();
        void Check(string x, string y, string name)
        {
            var tx = IdTokens(x).ToHashSet(StringComparer.Ordinal);
            if (IdTokens(y).Any(tx.Contains)) list.Add(name);
        }
        Check(a.Serial, b.Serial, "seri máy"); Check(a.Mac, b.Mac, "MAC"); Check(a.Disk, b.Disk, "seri ổ");
        return list;
    }

    public static string StatusText(SystemStatus s) => s switch
    {
        SystemStatus.OnSystem => "Có trên hệ thống",
        SystemStatus.IncompleteInfo => "Chưa đầy đủ thông tin",
        _ => "Chưa có trong hệ thống",
    };

    /// <summary>
    /// What a newer reading of a machine (scan or login) would change in its Dữ liệu tổng row: identifiers it adds or
    /// replaces (one it cannot read keeps the old value — never a loss), a maker for a row without one, a new host name.
    /// The unit stays the row's (filled only when the row has none). Change is null when nothing would change.
    /// </summary>
    public static (SystemMachine Proposed, string? Change) Merge(SystemMachine row, SystemMachine reading)
    {
        var a = MachineIds.Parse(row.Ids);
        var b = MachineIds.Parse(reading.Ids);
        var parts = new List<string>();
        string Slot(string old, string now, string name)
        {
            var o = IdTokens(old).ToHashSet(StringComparer.Ordinal);
            var n = IdTokens(now).ToHashSet(StringComparer.Ordinal);
            if (n.Count == 0 || n.IsSubsetOf(o)) return old;                 // nothing new in this slot
            parts.Add((o.Count == 0 || o.IsSubsetOf(n) ? "+ " : "đổi ") + name);
            return now;
        }
        var ids = MachineIds.Join(Slot(a.Serial, b.Serial, "seri máy"), Slot(a.Mac, b.Mac, "MAC"), Slot(a.Disk, b.Disk, "seri ổ"));
        var maker = row.Maker;
        if (string.IsNullOrWhiteSpace(maker) && !string.IsNullOrWhiteSpace(reading.Maker)) { maker = reading.Maker; parts.Add("+ Hãng"); }
        else if (!string.IsNullOrWhiteSpace(maker) && reading.Maker is { } longer && longer.Length > maker.Length
                 && longer.StartsWith(maker, StringComparison.OrdinalIgnoreCase)) { maker = longer; parts.Add("+ Model"); }
        var host = row.Hostname;
        if (!string.IsNullOrWhiteSpace(reading.Hostname) && !string.Equals(host, reading.Hostname, StringComparison.OrdinalIgnoreCase))
        { host = reading.Hostname; parts.Add(row.Hostname is null ? "+ tên máy" : "tên máy mới"); }
        var unit = row.Unit;
        if (string.IsNullOrWhiteSpace(unit) && !string.IsNullOrWhiteSpace(reading.Unit)) { unit = reading.Unit; parts.Insert(0, "+ đơn vị"); }
        return parts.Count == 0 ? (row, null) : (row with { Unit = unit, Ids = ids, Maker = maker, Hostname = host }, string.Join(", ", parts));
    }

    public sealed record Result(IReadOnlyList<CompareRow> Report, IReadOnlyList<SystemMachine> Master, IReadOnlyList<SystemMachine> Removed,
        IReadOnlyList<PendingScan> New)
    {
        /// <summary>The machines of Dữ liệu tổng without any scan, as rows (not part of <see cref="Report"/>).</summary>
        public IReadOnlyList<CompareRow> Unscanned { get; init; } = Array.Empty<CompareRow>();
    }

    /// <summary>When each machine was scanned for the first time; one machine = <see cref="Compatible"/>, as in <see cref="Run"/>.</summary>
    public static List<DateTimeOffset> FirstScans(IEnumerable<ScanHistoryItem> history)
    {
        var first = new List<DateTimeOffset>();
        var seen = new MachineIndex(new List<SystemMachine>());
        foreach (var h in history.OrderBy(x => x.Ts))
        {
            var ids = PositionalIds(h.Report.Hardware);
            if (ScanTokens(h.Report.Hardware).Count > 0 && seen.FindCompatible(ids) >= 0) continue;
            seen.Add(new SystemMachine(null, null, ids));
            first.Add(h.Ts);
        }
        return first;
    }

    public static Result Run(IReadOnlyList<SystemMachine> master, IReadOnlyList<ScanHistoryItem> history)
    {
        var working = (master ?? new List<SystemMachine>()).ToList();
        var removed = new List<SystemMachine>();
        var fresh = new List<PendingScan>();
        var report = new List<CompareRow>();
        var seenList = new List<SystemMachine>();   // identifiers of machines already processed
        var seen = new MachineIndex(seenList);
        var index = new MachineIndex(working);
        var matched = new HashSet<int>();
        int stt = 0;

        foreach (var h in (history ?? new List<ScanHistoryItem>()).OrderByDescending(x => x.Ts))
        {
            var hw = h.Report.Hardware;
            var toks = ScanTokens(hw);
            var positional = PositionalIds(hw);
            if (toks.Count > 0 && seen.FindCompatible(positional) >= 0) continue;   // an older scan of a machine already seen
            seen.Add(new SystemMachine(null, null, positional));

            var unit = h.Report.Unit;
            var scannedIds = Display(hw);
            var complete = Complete(hw);

            int mi = index.FindCompatible(positional);
            var match = mi >= 0 ? working[mi] : null;
            if (mi >= 0) matched.Add(mi);

            // A machine scanned under another unit: the move waits for the admin's approval; the master keeps the old unit.
            var moved = match != null && !string.IsNullOrWhiteSpace(match.Unit) && !string.IsNullOrWhiteSpace(unit)
                        && !string.Equals(match.Unit, unit, StringComparison.OrdinalIgnoreCase);
            string? note = moved ? $"Chờ duyệt chuyển đơn vị: {match!.Unit} → {unit}" : null;

            SystemStatus status = !complete ? SystemStatus.IncompleteInfo
                                : match != null ? SystemStatus.OnSystem
                                : SystemStatus.NotOnSystem;

            var maker = Maker(hw.Manufacturer, hw.Model);
            var entry = new SystemMachine(unit, h.Hostname, PositionalIds(hw), maker);
            if (match == null)
            {
                // Not in Dữ liệu tổng yet, complete or not: the admin approves it first. Say which machine it looks like.
                var lookalike = index.FindShared(positional) is var li and >= 0 ? working[li] : null;
                var like = lookalike is null ? null
                    : $"Trùng {string.Join(", ", Shared(lookalike.Ids, positional))} với {lookalike.Unit} · {lookalike.Hostname ?? "(chưa có tên máy)"}";
                fresh.Add(new PendingScan(entry, h.Ts, Note: like));
                report.Add(new CompareRow(++stt, unit, h.Hostname, scannedIds, null, status, like, maker) { Ids = positional, Scanned = h.Ts });
                continue;
            }
            // Dữ liệu tổng is never changed here: a move or anything the scan adds waits in Chờ duyệt.
            var (proposed, change) = Merge(match, entry);
            if (moved || change != null)
                fresh.Add(new PendingScan(moved ? proposed with { Unit = unit } : proposed, h.Ts, moved ? match.Unit : null, change));
            if (change != null) note = note == null ? "Chờ duyệt bổ sung: " + change : note + "; bổ sung: " + change;
            report.Add(new CompareRow(++stt, unit, h.Hostname, scannedIds, match.Ids, status, note, match.Maker ?? maker) { Ids = positional, Scanned = h.Ts });
        }
        var unscanned = working.Where((_, i) => !matched.Contains(i)).Select(m => new CompareRow(++stt, m.Unit, m.Hostname, "", m.Ids,
            MachineIds.Parse(m.Ids).Complete ? SystemStatus.OnSystem : SystemStatus.IncompleteInfo, null, m.Maker) { Ids = m.Ids }).ToList();
        return new Result(report, working, removed, fresh) { Unscanned = unscanned };
    }
}
