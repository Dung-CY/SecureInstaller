namespace Installer.Core.Scanning;

/// <summary>
/// Finds a machine in a list by its identifiers without scanning the whole list: rows are indexed by every identifier
/// token (serial, MACs, disk serials, canonicalised), so a lookup only checks the few rows sharing one. Answers match
/// a linear search in list order (the lowest index wins). 10,000 scans against 10,000 rows drops from minutes to
/// well under a second.
/// </summary>
public sealed class MachineIndex
{
    private readonly List<SystemMachine> _list;
    private readonly Dictionary<string, List<int>> _byToken = new(StringComparer.Ordinal);

    /// <summary>Indexes <paramref name="list"/>; later changes must go through <see cref="Add"/> and <see cref="Replace"/>.</summary>
    public MachineIndex(List<SystemMachine> list)
    {
        _list = list;
        for (var i = 0; i < list.Count; i++) Index(i);
    }

    private void Index(int i)
    {
        foreach (var t in MachineSystemCompare.Tokens(_list[i].Ids))
        {
            if (!_byToken.TryGetValue(t, out var rows)) _byToken[t] = rows = new();
            if (rows.Count == 0 || rows[^1] != i) rows.Add(i);
        }
    }

    /// <summary>Rows sharing any identifier with <paramref name="ids"/>, in list order.</summary>
    private IEnumerable<int> Candidates(string? ids)
    {
        var set = new SortedSet<int>();
        foreach (var t in MachineSystemCompare.Tokens(ids))
            if (_byToken.TryGetValue(t, out var rows)) set.UnionWith(rows);
        return set;
    }

    /// <summary>The first row that is the same machine (<see cref="MachineSystemCompare.Compatible"/>); -1 when none.</summary>
    public int FindCompatible(string? ids)
    {
        foreach (var i in Candidates(ids))
            if (MachineSystemCompare.Compatible(_list[i].Ids, ids)) return i;
        return -1;
    }

    /// <summary>Every row that is the same machine.</summary>
    public IEnumerable<int> AllCompatible(string? ids) => Candidates(ids).Where(i => MachineSystemCompare.Compatible(_list[i].Ids, ids));

    /// <summary>The first row sharing any identifier (a look-alike); -1 when none.</summary>
    public int FindShared(string? ids)
    {
        foreach (var i in Candidates(ids))
            if (MachineSystemCompare.SameMachine(_list[i].Ids, ids)) return i;
        return -1;
    }

    public void Add(SystemMachine m) { _list.Add(m); Index(_list.Count - 1); }

    /// <summary>Old tokens stay indexed; every lookup re-checks the row itself, so a stale token only costs a check.</summary>
    public void Replace(int i, SystemMachine m) { _list[i] = m; Index(i); }
}
