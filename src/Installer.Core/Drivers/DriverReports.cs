using System.Text.Json;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Server;
using Installer.Core.Vault;

namespace Installer.Core.Drivers;

/// <summary>One row of Quản trị › "Thiết bị chưa có driver". Missing: "Chưa có driver" (device unusable) vs "Kho chưa có driver" (works, vault lacks it).</summary>
public record DriverWantRow(string Key, DeviceKind Kind, string Name, bool Missing, List<string> HardwareIds, List<string> CompatibleIds,
    int Machines, List<string> Units, DateTimeOffset LastSeen, string? RunningVersion, string? RunningProvider);

/// <summary>Body of thieu-driver-yyyyMMdd-HHmm.json, read by the Cập nhật app.</summary>
public record DriverWantList(int Format, DateTimeOffset Created, List<DriverWantRow> Devices);

public record DriverInstallStats(int Drivers, int Machines, Dictionary<string, List<(string Host, string? Unit)>> ByDriver);

/// <summary>The Detail of driver-missing / driver-seen (and driver-install, driver-problem) log entries.
/// Problem, Tried: driver-problem only.</summary>
public record DriverReport(UsbDevice Device, string? Unit, string? Note = null, string? Problem = null, string? Tried = null);

public static class DriverReports
{
    public const string MissingAction = "driver-missing";
    public const string SeenAction = "driver-seen";
    public const string InstallAction = "driver-install";
    /// <summary>A problem the self-repair could not fix; <see cref="ProblemDoneAction"/> is the admin's "Đã xử lý" mark.</summary>
    public const string ProblemAction = "driver-problem";
    public const string ProblemDoneAction = "driver-problem-done";
    public static readonly TimeSpan Window = TimeSpan.FromDays(90);

    public static string Detail(UsbDevice d, string? unit, string? note = null) => JsonSerializer.Serialize(new DriverReport(d, unit, note), Json.Options);

    /// <summary>Log entries for devices the vault has no driver for; each device key at most once per local day per machine
    /// (stateFile: key → yyyy-MM-dd). A broken or read-only state file never stops the report.</summary>
    public static IEnumerable<LogEntry> ToLog(IEnumerable<UsbDevice> devices, Catalog c, string user, string host, string? unit,
        DateTimeOffset now, string stateFile)
    {
        var today = now.ToString("yyyy-MM-dd"); // the date in now's own offset: callers pass DateTimeOffset.Now, the machine's local day
        var state = ReportedOn(today, stateFile);

        var entries = new List<LogEntry>();
        foreach (var d in devices)
        {
            var action = d.NeedsDriver ? MissingAction
                : d.ErrorCode == 0 && d.InfName?.StartsWith("oem", StringComparison.OrdinalIgnoreCase) == true ? SeenAction : null;
            if (action is null || DriverMatcher.Best(d, c.Drivers) != null) continue;
            var key = $"{action}|{d.Kind}|{d.Key}";
            if (!state.TryAdd(key, today)) continue;
            entries.Add(new LogEntry(now, user, host, null, action, null, null, "ok", null, Detail(d, unit)));
        }
        if (entries.Count > 0) Save(state, stateFile);
        return entries;
    }

    static Dictionary<string, string> ReportedOn(string today, string stateFile)
    {
        Dictionary<string, string> state;
        try { state = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(stateFile)) ?? new(); }
        catch { state = new(); }
        return state.Where(kv => kv.Value == today).ToDictionary(kv => kv.Key, kv => kv.Value);
    }

    static void Save(Dictionary<string, string> state, string stateFile)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(stateFile))!);
            File.WriteAllText(stateFile, JsonSerializer.Serialize(state));
        }
        catch { }
    }

    /// <summary>The log entry for a repair that did not fix the device: what is still wrong and what was tried. The problems found at the
    /// start (by the repair, else those of before) count as left when the read after the repair failed or was incomplete. What the user was told
    /// to do (paper, disk, cable) is not for the admin. Null when it is fixed, no problem is known, or every problem left was already
    /// reported for this device today. stateFile: the same as for ToLog.</summary>
    public static LogEntry? ToProblemLog(DeviceState before, RepairResult result, string user, string host, string? unit,
        DateTimeOffset now, string stateFile)
    {
        IReadOnlyList<DeviceProblem> left = result.Fixed ? Array.Empty<DeviceProblem>()
            : result.After is { Complete: true } after ? after.Problems
            : (result.After?.Problems ?? Array.Empty<DeviceProblem>()).UnionBy(result.Found ?? before.Problems, p => (p.Kind, p.Code)).ToList();
        if (result.Advice) left = left.Where(p => p.Advice is null).ToList();
        var today = now.ToString("yyyy-MM-dd");
        var state = ReportedOn(today, stateFile);
        // every problem is marked, also the ones after the first new one
        if (left.Count(p => state.TryAdd($"{ProblemAction}|{before.Id}|{p.Kind}|{p.Code}", today)) == 0) return null;
        Save(state, stateFile);

        var problem = string.Join("; ", left.Select(p => p.Short));
        var tried = string.Join("; ", result.Steps.Where(s => s.Outcome != Strings.RepairNotFixed).Select(s => $"{s.Text}: {s.Outcome}"));
        var note = tried.Length == 0 ? problem : string.Format(Strings.ProblemTried, problem, tried);
        return new LogEntry(now, user, host, null, ProblemAction, null, null, "Failed", null,
            JsonSerializer.Serialize(new DriverReport(before.Device, unit, note, problem, tried.Length == 0 ? null : tried), Json.Options));
    }

    static DriverReport? Parse(string? detail)
    {
        if (detail is null) return null;
        try
        {
            return JsonSerializer.Deserialize<DriverReport>(detail, Json.Options) is
                { Device: { Key: not null, Name: not null, HardwareIds: not null, CompatibleIds: not null } } r ? r : null;
        }
        catch { return null; }
    }

    /// <summary>Groups the last 90 days of reports by device; rows the vault now has a driver for are dropped. Missing rows first.</summary>
    public static List<DriverWantRow> Aggregate(IEnumerable<LogEntry> entries, Catalog c, DateTimeOffset now) =>
        entries.Where(e => e.Action is MissingAction or SeenAction && e.Ts >= now - Window)
            .Select(e => (e, r: Parse(e.Detail)))
            .Where(x => x.r != null)
            .GroupBy(x => (x.r!.Device.Key.ToUpperInvariant(), x.r.Device.Kind))
            .Select(g =>
            {
                var newest = g.MaxBy(x => x.e.Ts);
                var dev = newest.r!.Device;
                if (DriverMatcher.Best(dev, c.Drivers) != null) return null;
                var seen = g.Where(x => x.e.Action == SeenAction).OrderByDescending(x => x.e.Ts).Select(x => x.r!.Device).FirstOrDefault();
                return new DriverWantRow(dev.Key, dev.Kind, dev.Name, g.Any(x => x.e.Action == MissingAction), dev.HardwareIds, dev.CompatibleIds,
                    g.Select(x => Machine(x.e)).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                    g.Select(x => x.r!.Unit).Where(u => !string.IsNullOrWhiteSpace(u)).Distinct(StringComparer.OrdinalIgnoreCase)
                        .Order(StringComparer.OrdinalIgnoreCase).ToList()!,
                    newest.e.Ts, seen?.DriverVer, seen?.Provider);
            })
            .OfType<DriverWantRow>()
            .OrderByDescending(r => r.Missing).ThenByDescending(r => r.Machines).ThenByDescending(r => r.LastSeen)
            .ToList();

    /// <summary>Writes the rows to folder\thieu-driver-yyyyMMdd-HHmm.json; returns its path.</summary>
    public static string Export(IEnumerable<DriverWantRow> rows, string folder, DateTimeOffset now)
    {
        var path = Path.Combine(folder, $"thieu-driver-{now:yyyyMMdd-HHmm}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new DriverWantList(1, now, rows.ToList()), Json.Options));
        return path;
    }

    /// <summary>Server: one full read per action (Take = all: the backend pages and filters on its side). The folder backend ignores
    /// Action/From and decrypts the whole log on every read, so it is read once and filtered here.</summary>
    public static List<LogEntry> ReadAll(IAdminBackend admin, DateTimeOffset now) => admin.IsServer
        ? Read(admin, MissingAction, now - Window).Concat(Read(admin, SeenAction, now - Window)).ToList()
        : admin.ReadLogs(new LogQuery(From: now - Window, Take: int.MaxValue))
            .Where(e => e.Action is MissingAction or SeenAction && e.Ts >= now - Window).ToList();

    public static List<LogEntry> ReadInstalls(IAdminBackend admin) => Read(admin, InstallAction, null).ToList();

    static IEnumerable<LogEntry> Read(IAdminBackend admin, string action, DateTimeOffset? from) =>
        admin.ReadLogs(new LogQuery(From: from, Action: action, Take: int.MaxValue))
            .Where(e => e.Action == action && (from is null || e.Ts >= from));

    /// <summary>Successful driver-install entries per vault driver, one per machine (BIOS serial, else host name).</summary>
    public static DriverInstallStats Installs(IEnumerable<LogEntry> driverInstallEntries, Catalog c)
    {
        var inVault = (c.Drivers ?? new()).Select(d => d.PackageId).ToHashSet();
        var ok = driverInstallEntries
            .Where(e => e.Action == InstallAction && e.Status is "Success" or "RebootRequired" && e.PackageId != null && inVault.Contains(e.PackageId))
            .OrderByDescending(e => e.Ts).ToList();
        var byDriver = ok.GroupBy(e => e.PackageId!).ToDictionary(g => g.Key,
            g => g.DistinctBy(e => Machine(e), StringComparer.OrdinalIgnoreCase).Select(e => (e.Hostname, Parse(e.Detail)?.Unit)).ToList());
        return new DriverInstallStats(inVault.Count, ok.Select(Machine).Distinct(StringComparer.OrdinalIgnoreCase).Count(), byDriver);
    }

    static string Machine(LogEntry e) => string.IsNullOrWhiteSpace(e.BiosSerial) ? e.Hostname : e.BiosSerial;
}
