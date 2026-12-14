using Installer.Core.Platform;
using System.Globalization;
using System.Text.Json;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Server;
using Installer.Core.Vault;

namespace Installer.Core.Drivers;

/// <summary>One "no vault driver" row of Quản trị › "Thiết bị cần xử lý". Missing: "Chưa có driver" (device unusable) vs "Kho chưa có driver" (works, vault lacks it).
/// Have: the DriverVer the vault holds, on the rows of <see cref="DriverReports.VaultRows"/> only: wanted is a newer one.</summary>
public record DriverWantRow(string Key, DeviceKind Kind, string Name, bool Missing, List<string> HardwareIds, List<string> CompatibleIds,
    int Machines, List<string> Units, DateTimeOffset LastSeen, string? RunningVersion, string? RunningProvider, string? Have = null);

/// <summary>Body of thieu-driver-yyyyMMdd-HHmm.json, read by the Cập nhật app.</summary>
public record DriverWantList(int Format, DateTimeOffset Created, List<DriverWantRow> Devices);

/// <summary>One problem row of Quản trị › "Thiết bị cần xử lý": Device.Missing is not used; Reports: machine → the times (Unix ms) of its
/// reports, what "Đánh dấu đã xử lý" covers.</summary>
public record DeviceProblemRow(DriverWantRow Device, string State, string? Tried, Dictionary<string, List<long>> Reports);

public record DriverInstallStats(int Drivers, int Machines, Dictionary<string, List<(string Host, string? Unit)>> ByDriver);

/// <summary>The Detail of driver-missing / driver-seen (and driver-install, driver-problem) log entries.
/// Problem, Tried: driver-problem only.</summary>
public record DriverReport(UsbDevice Device, string? Unit, string? Note = null, string? Problem = null, string? Tried = null);

public static class DriverReports
{
    /// <summary>Under %ProgramData%\SecureInstaller: what this PC has reported already.</summary>
    public const string StateFile = "driver-reports.json";
    public const string MissingAction = "driver-missing";
    public const string SeenAction = "driver-seen";
    public const string InstallAction = "driver-install";
    /// <summary>A problem the self-repair could not fix; <see cref="ProblemDoneAction"/> is the admin's "Đã xử lý" mark.</summary>
    public const string ProblemAction = "driver-problem";
    public const string ProblemDoneAction = "driver-problem-done";
    /// <summary>The PC that reported a problem read the device again and it works: its reports hide by themselves.</summary>
    public const string ProblemFixedAction = "driver-problem-fixed";
    public static readonly TimeSpan Window = TimeSpan.FromDays(90);

    public static string Detail(UsbDevice d, string? unit, string? note = null) => JsonSerializer.Serialize(new DriverReport(d, unit, note), Json.Options);

    /// <summary>Log entries for devices the vault has no driver for; each device key at most once per local day per machine
    /// (stateFile: key → yyyy-MM-dd). A broken or read-only state file never stops the report.</summary>
    public static IEnumerable<LogEntry> ToLog(IEnumerable<UsbDevice> devices, Catalog c, string user, string host, string? unit,
        DateTimeOffset now, string stateFile)
    {
        var today = now.ToString("yyyy-MM-dd"); // the date in now's own offset: callers pass Clock.Now, the machine's local day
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
        return state.Where(kv => kv.Value == today || kv.Key.StartsWith(OpenPrefix)).ToDictionary(kv => kv.Key, kv => kv.Value);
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
        var (openKey, dev) = ($"{OpenPrefix}{before.Device.Kind}|{before.Device.Key}|{before.Id}", before.Device);
        var last = Open(state.GetValueOrDefault(openKey));
        var old = last?.At ?? new();
        state[openKey] = JsonSerializer.Serialize(new OpenReport(before.Id, dev.Key, dev.Kind, dev.Name, dev.HardwareIds,
            old.Where(at => at >= (now - Window).ToUnixTimeMilliseconds()).Append(now.ToUnixTimeMilliseconds()).ToList(),
            last?.Print == true || left.Any(p => p.Kind == ProblemKind.PrintError)));
        Save(state, stateFile);

        var problem = string.Join("; ", left.Select(p => p.Short));
        var tried = string.Join("; ", result.Steps.Where(s => s.Outcome != Strings.RepairNotFixed).Select(s => $"{s.Text}: {s.Outcome}"));
        var note = tried.Length == 0 ? problem : string.Format(Strings.ProblemTried, problem, tried);
        return new LogEntry(now, user, host, null, ProblemAction, null, null, "Failed", null,
            JsonSerializer.Serialize(new DriverReport(before.Device, unit, note, problem, tried.Length == 0 ? null : tried), Json.Options));
    }

    const string OpenPrefix = "open|";

    /// <summary>Kept in the state file until the device works: what this PC reported of it (At: the times, Unix ms). Print: a print
    /// error was among it; Windows forgets those after a day, so reading no problem does not prove it fixed.</summary>
    sealed record OpenReport(string Id, string Key, DeviceKind Kind, string Name, List<string> HardwareIds, List<long> At, bool Print = false);

    static OpenReport? Open(string? json)
    {
        try { return json != null && JsonSerializer.Deserialize<OpenReport>(json) is { Id: not null, Key: not null, HardwareIds: not null, At: not null } o ? o : null; }
        catch { return null; }
    }

    /// <summary>The log entry for devices this PC reported and now reads as healthy, whatever fixed them; null when there is none. The same
    /// fault may then be reported again the same day. A device moved to another USB port can get a new id: it is then known by its model, when
    /// the old id is gone and no device of that model is broken. repaired: the id of a device a repair just fixed.</summary>
    public static LogEntry? ToFixedLog(IReadOnlyList<DeviceState> states, string user, string host, DateTimeOffset now, string stateFile, string? repaired = null)
    {
        static bool Is(DeviceState s, OpenReport o) => s.Id.Equals(o.Id, StringComparison.OrdinalIgnoreCase) || s.DeviceIds.Contains(o.Id, StringComparer.OrdinalIgnoreCase);
        var state = ReportedOn(now.ToString("yyyy-MM-dd"), stateFile);
        var marks = new List<Mark>();
        foreach (var (key, json) in state.Where(kv => kv.Key.StartsWith(OpenPrefix)).ToList())
        {
            if (Open(json) is not { } o) { state.Remove(key); continue; }
            var same = states.Where(s => Is(s, o)).ToList();
            if (same.Count == 0) same = states.Where(s => s.Device.Kind == o.Kind && s.Device.HardwareIds.Intersect(o.HardwareIds, StringComparer.OrdinalIgnoreCase).Any()).ToList();
            if (same.Count == 0 || same.Any(s => !s.Healthy) || o.Print && !same.Any(s => s.Id.Equals(repaired, StringComparison.OrdinalIgnoreCase))) continue;
            marks.Add(new(o.Key.ToUpperInvariant(), o.Kind, new() { [host] = o.At }, o.Name));
            state.Remove(key);
            foreach (var k in state.Keys.Where(k => k.StartsWith($"{ProblemAction}|{o.Id}|")).ToList()) state.Remove(k);
        }
        if (marks.Count == 0) return null;
        Save(state, stateFile);
        return new LogEntry(now, user, host, null, ProblemFixedAction, null, null, "ok", null, JsonSerializer.Serialize(marks));
    }

    /// <summary>Reports come from any client: too long, broken or incomplete ones are skipped, and what is left is short plain text.</summary>
    internal static DriverReport? Parse(string? detail)
    {
        if (detail is null || detail.Length > 64 * 1024) return null;
        try
        {
            if (JsonSerializer.Deserialize<DriverReport>(detail, Json.Options) is not { Device: { HardwareIds: not null, CompatibleIds: not null } d } r
                || Clean(d.Key) is not { } key || !Enum.IsDefined(d.Kind)) return null;
            List<string> Ids(List<string> ids) => ids.Select(i => Clean(i)).OfType<string>().Take(50).ToList();
            return new(d with { Key = key, Name = Clean(d.Name) ?? key, HardwareIds = Ids(d.HardwareIds), CompatibleIds = Ids(d.CompatibleIds),
                    Provider = Clean(d.Provider), DriverVer = Clean(d.DriverVer) },
                Clean(r.Unit), Clean(r.Note, 300), Clean(r.Problem, 300), Clean(r.Tried, 1000));
        }
        catch { return null; }
    }

    /// <summary>One line without control, direction and surrogate characters, cut at max; null when nothing is left.</summary>
    static string? Clean(string? s, int max = 200)
    {
        if (s is null) return null;
        s = string.Concat(s.Where(c => !char.IsSurrogate(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format).Select(c => char.IsControl(c) ? ' ' : c));
        s = string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return s.Length == 0 ? null : s.Length > max ? s[..max] : s;
    }

    static string MachineKey(LogEntry e) => (Clean(Machine(e)) ?? "").ToUpperInvariant();

    sealed record Seen(LogEntry Entry, DriverReport Report)
    {
        public string Machine { get; } = MachineKey(Entry);
        public bool IsMissing => Entry.Action == MissingAction;
        public long At => Entry.Ts.ToUnixTimeMilliseconds();
    }

    /// <summary>The readable reports of the last 90 days, by device model.</summary>
    static IEnumerable<IGrouping<(string Key, DeviceKind Kind), Seen>> ByDevice(IEnumerable<LogEntry> entries, Func<LogEntry, bool> wanted, DateTimeOffset now,
        Func<(string Key, DeviceKind Kind), Seen, bool>? keep = null) =>
        entries.Where(e => wanted(e) && e.Ts >= now - Window)
            .Select(e => Parse(e.Detail) is { } r ? new Seen(e, r) : null).OfType<Seen>()
            .Select(x => (Id: (Key: x.Report.Device.Key.ToUpperInvariant(), x.Report.Device.Kind), x))
            .Where(x => keep?.Invoke(x.Id, x.x) != false)
            .GroupBy(x => x.Id, x => x.x);

    /// <summary>The newest report of each machine: a machine counts once, in the state it had last.</summary>
    static IEnumerable<Seen> Newest(IEnumerable<Seen> reports) =>
        reports.GroupBy(x => x.Machine).Select(m => m.OrderByDescending(x => x.Entry.Ts).ThenByDescending(x => x.IsMissing).First());

    static DriverWantRow Row(UsbDevice dev, bool missing, IReadOnlyCollection<Seen> machines, UsbDevice? running) =>
        new(dev.Key, dev.Kind, dev.Name, missing, dev.HardwareIds, dev.CompatibleIds, machines.Count, Units(machines.Select(x => x.Report.Unit)),
            machines.Max(x => x.Entry.Ts), running?.DriverVer, running?.Provider);

    static List<string> Units(IEnumerable<string?> units) =>
        units.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The last 90 days of driver-missing / driver-seen reports, one row per device and state; devices the vault now has a driver
    /// for are dropped. Missing rows first.</summary>
    public static List<DriverWantRow> Aggregate(IEnumerable<LogEntry> entries, Catalog c, DateTimeOffset now) =>
        ByDevice(entries, e => e.Action is MissingAction or SeenAction, now)
            .SelectMany(g =>
            {
                var dev = g.MaxBy(x => x.Entry.Ts)!.Report.Device;
                if (DriverMatcher.Best(dev, c.Drivers) != null) return Enumerable.Empty<DriverWantRow>();
                var running = g.Where(x => !x.IsMissing).MaxBy(x => x.Entry.Ts)?.Report.Device;
                return Newest(g).GroupBy(x => x.IsMissing).Select(s => Row(dev, s.Key, s.ToList(), running));
            })
            .OrderByDescending(r => r.Missing).ThenByDescending(r => r.Machines).ThenByDescending(r => r.LastSeen)
            .ToList();

    /// <summary>For the export: a device that is missing on one machine and works on another is listed once, as missing.</summary>
    public static List<DriverWantRow> OnePerDevice(IEnumerable<DriverWantRow> rows) =>
        rows.GroupBy(r => (r.Key.ToUpperInvariant(), r.Kind)).Select(g => g.OrderByDescending(r => r.Missing).First() with
        { Machines = g.Sum(r => r.Machines), Units = Units(g.SelectMany(r => r.Units)), LastSeen = g.Max(r => r.LastSeen) }).ToList();

    /// <summary>The driver-problem reports of the last 90 days that no admin marked done and whose PC has not seen the device work since, one
    /// row per device and state. A mark names the reports it covers (machine + time), so no two clocks are ever compared: every report it does
    /// not name brings the row back. A PC's own "fixed" mark covers only that PC's reports, whatever it says.</summary>
    public static List<DeviceProblemRow> Problems(IEnumerable<LogEntry> entries, DateTimeOffset now)
    {
        var all = entries.ToList();
        var done = all.Where(e => e.Action == ProblemDoneAction).SelectMany(e => Marks(e.Detail))
            .SelectMany(m => m.Reports.SelectMany(r => (r.Value ?? new()).Select(at => (m.Key, m.Kind, r.Key, at))))
            .Concat(all.Where(e => e.Action == ProblemFixedAction).SelectMany(e => Marks(e.Detail).SelectMany(m => m.Reports.Values
                .SelectMany(v => v ?? new()).Select(at => (m.Key, m.Kind, MachineKey(e), at))))).ToHashSet();
        return ByDevice(all, e => e.Action == ProblemAction, now, (id, x) => !done.Contains((id.Key, id.Kind, x.Machine, x.At)))
            .SelectMany(g =>
            {
                var times = g.ToLookup(x => x.Machine, x => x.At);
                return Newest(g).Where(x => !NoVaultDriver(x.Report)).GroupBy(x => StateOf(x.Report), StringComparer.OrdinalIgnoreCase).Select(s =>
                {
                    var machines = s.ToList();
                    var newest = machines.MaxBy(x => x.Entry.Ts)!;
                    return new DeviceProblemRow(Row(newest.Report.Device, false, machines, null), s.Key, newest.Report.Tried,
                        machines.ToDictionary(m => m.Machine, m => times[m.Machine].ToList()));
                });
            })
            .OrderByDescending(r => r.Device.Machines).ThenByDescending(r => r.Device.LastSeen)
            .ToList();
    }

    /// <summary>All that is wrong is the driver the vault lacks: the device is already listed as "Chưa có driver".</summary>
    static bool NoVaultDriver(DriverReport r) => r.Problem == Strings.ProblemNoDriverShort && Reinstall(r, Strings.RepairNoVaultDriver);

    /// <summary>The report's "Cài lại driver từ kho" step ended with one of these outcomes.</summary>
    static bool Reinstall(DriverReport r, params string[] outcomes) => outcomes.Any(o => (r.Tried + ";").Contains($"{Strings.RepairDriver}: {o};"));

    /// <summary>"Cài lỗi (mã 43)" only when the vault driver was installed and the device still has that code; else "Có lỗi: " + the problem.</summary>
    internal static string StateOf(DriverReport r)
    {
        if ((r.Problem ?? r.Note) is not { } problem) return "Có lỗi";
        var reinstalled = Reinstall(r, Strings.RepairDriverDone, Strings.DriverInstallFailed, Strings.DriverNotTaken);
        var device = Strings.ProblemDeviceShort.Split('(')[0];
        return !reinstalled || problem.Contains(';') ? $"Có lỗi: {problem}"
            : problem == Strings.ProblemNoDriverShort ? "Cài lỗi (mã 28)"
            : problem.StartsWith(device) ? $"Cài lỗi {problem[device.Length..]}" : $"Có lỗi: {problem}";
    }

    /// <summary>Detail of driver-problem-done, one per marked row: the device and the reports covered (machine → times in Unix ms).
    /// Name: for the log screen; null in the first marks.</summary>
    sealed record Mark(string Key, DeviceKind Kind, Dictionary<string, List<long>> Reports, string? Name = null);

    static IEnumerable<Mark> Marks(string? detail)
    {
        if (detail?.Length > 1024 * 1024) return Array.Empty<Mark>();   // any client can send one
        try { return JsonSerializer.Deserialize<List<Mark?>>(detail ?? "[]")?.OfType<Mark>().Where(m => m.Key != null && m.Reports != null).ToList() ?? new(); }
        catch { return Array.Empty<Mark>(); }
    }

    /// <summary>A mark's Detail for people: up to three device names, else how many; null when it cannot be read.</summary>
    public static string? DoneText(string? detail)
    {
        var names = Marks(detail).Select(m => Clean(m.Name) ?? Clean(m.Key)).OfType<string>().Distinct().ToList();
        return names.Count switch { 0 => null, <= 3 => string.Join(", ", names), var n => $"{n} thiết bị" };
    }

    /// <summary>The entry behind "Đánh dấu đã xử lý".</summary>
    public static LogEntry DoneLog(IEnumerable<DeviceProblemRow> rows, string user, string host, DateTimeOffset now) =>
        new(now, user, host, null, ProblemDoneAction, null, null, "ok", null,
            JsonSerializer.Serialize(rows.Select(r => new Mark(r.Device.Key.ToUpperInvariant(), r.Device.Kind, r.Reports, r.Device.Name))));

    /// <summary>The vault's own drivers as a list for the Cập nhật app to look for newer ones; a driver the vault already has a newer one for is left out.</summary>
    public static List<DriverWantRow> VaultRows(Catalog c, DateTimeOffset now) =>
        (c.Drivers ?? new()).Select(d => new UsbDevice("", d.HardwareIds.FirstOrDefault(i => !DriverMatcher.IsClassId(i)) ?? "",
                d.Class == "Image" ? DeviceKind.Scanner : DeviceKind.Printer, d.Name, d.HardwareIds, new(), 0) is var dev
                && dev.Key.Length > 0 && DriverMatcher.Best(dev with { HardwareIds = new() { dev.Key } }, c.Drivers) == d
                ? new DriverWantRow(dev.Key, dev.Kind, d.Name, false, d.HardwareIds, new(), 0, new(), now, null, d.Provider, d.DriverVer ?? "") : null)
            .OfType<DriverWantRow>().OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    public const string MissingList = "thieu-driver", VaultList = "kiem-tra-driver";

    /// <summary>Writes the rows to folder\thieu-driver-yyyyMMdd-HHmm.json (or kiem-tra-driver-…); returns its path.</summary>
    public static string Export(IEnumerable<DriverWantRow> rows, string folder, DateTimeOffset now, string name = MissingList)
    {
        var path = Path.Combine(folder, $"{name}-{now:yyyyMMdd-HHmm}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new DriverWantList(1, now, rows.ToList()), Json.Options));
        return path;
    }

    /// <summary>Server: one full read per action (Take = all: the backend pages and filters on its side). The folder backend ignores
    /// Action/From and decrypts the whole log on every read, so it is read once and filtered here. On a server only the admin's own "done" marks count:
    /// any account can send a log entry, and the server stamps it with the sender. A forged "fixed" entry can hide only a report of the PC it names.</summary>
    public static List<LogEntry> ReadAll(IAdminBackend admin, DateTimeOffset now) => admin.IsServer
        ? new[] { MissingAction, SeenAction, ProblemAction, ProblemFixedAction }.SelectMany(a => Read(admin, a, now - Window))
            .Concat(Read(admin, ProblemDoneAction, null, admin.Username).Where(e => string.Equals(e.Username, admin.Username, StringComparison.OrdinalIgnoreCase))).ToList()
        : admin.ReadLogs(new LogQuery(Take: int.MaxValue))
            .Where(e => e.Action is ProblemDoneAction || e.Action is MissingAction or SeenAction or ProblemAction or ProblemFixedAction && e.Ts >= now - Window).ToList();

    public static List<LogEntry> ReadInstalls(IAdminBackend admin) => Read(admin, InstallAction, null).ToList();

    static IEnumerable<LogEntry> Read(IAdminBackend admin, string action, DateTimeOffset? from, string? user = null) =>
        admin.ReadLogs(new LogQuery(From: from, Action: action, User: user, Take: int.MaxValue))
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
