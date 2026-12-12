using System.Globalization;
using System.Management;
using System.Text.Json;
using System.Text.RegularExpressions;
using Installer.Core.Platform;
using Microsoft.Win32;

namespace Installer.Core.Drivers;

/// <summary>In the order the repair handles them: what stops everything else first.</summary>
public enum ProblemKind { ServiceStopped, NoDriver, Disabled, DeviceError, Offline, Paused, StuckJobs, PrintError }

/// <summary>One problem found on a device. Code: the ConfigManager code (DeviceError) or the Windows error (PrintError, 0 = the event
/// carries none, EventId says what happened). Count: stuck jobs.</summary>
public sealed record DeviceProblem(ProblemKind Kind, DeviceKind Device, uint Code = 0, int Count = 0, int EventId = 0)
{
    /// <summary>The row of the repair dialog.</summary>
    public string Text => Kind switch
    {
        ProblemKind.ServiceStopped => Device == DeviceKind.Printer ? Strings.ProblemSpooler : Strings.ProblemScanService,
        ProblemKind.NoDriver => Strings.ProblemNoDriver,
        ProblemKind.Disabled => Strings.ProblemDisabled,
        ProblemKind.DeviceError => string.Format(Strings.ProblemDevice, Code),
        ProblemKind.Offline => Strings.ProblemOffline,
        ProblemKind.Paused => Strings.ProblemPaused,
        ProblemKind.StuckJobs => string.Format(Strings.ProblemJobs, Count),
        _ => string.Format(Strings.ProblemPrint, Explain()),
    };

    /// <summary>For "Có lỗi: {0}".</summary>
    public string Short => Kind switch
    {
        ProblemKind.ServiceStopped => Device == DeviceKind.Printer ? Strings.ProblemSpoolerShort : Strings.ProblemScanServiceShort,
        ProblemKind.NoDriver => Strings.ProblemNoDriverShort,
        ProblemKind.Disabled => Strings.ProblemDisabledShort,
        ProblemKind.DeviceError => string.Format(Strings.ProblemDeviceShort, Code),
        ProblemKind.Offline => Strings.ProblemOfflineShort,
        ProblemKind.Paused => Strings.ProblemPausedShort,
        ProblemKind.StuckJobs => Strings.ProblemJobsShort,
        _ => Code == 0 ? Strings.ProblemPrintNoCodeShort : string.Format(Strings.ProblemPrintShort, Hex),
    };

    /// <summary>What only the user can do about a print error (paper, disk, cable); null for every other problem.</summary>
    internal string? Advice => Kind != ProblemKind.PrintError || Code is 0x15 or 0x37 or 0x3E3 or 0x48F && NamesDriver ? null : Code switch
    {
        0x1C => Strings.AdvicePaper,
        0x27 or 0x70 => Strings.AdviceDisk,
        0x15 or 0x37 or 0x3E3 or 0x48F => Strings.AdviceCable,
        _ => null,
    };

    /// <summary>The event itself says the driver or its print processor is missing or was not installed.</summary>
    internal bool NamesDriver => EventId is 215 or 319 or 365 or 367;

    string Hex => "0x" + Code.ToString("X");

    string Explain() => (Code, EventId) switch
    {
        (0x2, _) => Strings.PrintErrorMissingFile,
        (0x5, _) => Strings.PrintErrorAccess,
        (0x57, _) => Strings.PrintErrorParameter,
        (0x7E, _) => Strings.PrintErrorModule,
        (0x3E3, _) => Strings.PrintErrorAborted,
        (0x6BA, _) => Strings.PrintErrorSpooler,
        (0x709, _) => Strings.PrintErrorName,
        (0x1C, _) => string.Format(Strings.PrintErrorPaper, Hex),
        (0x27 or 0x70, _) => string.Format(Strings.PrintErrorDisk, Hex),
        (0x15 or 0x37 or 0x48F, _) => string.Format(Strings.PrintErrorCable, Hex),
        (0, 319) => Strings.PrintErrorNoDriver,
        (0, 320) => Strings.PrintErrorNoPort,
        (0, _) => Strings.PrintErrorProcessor,
        _ => string.Format(Strings.PrintErrorOther, Hex),
    };
}

/// <summary>The Windows print queue of a USB printer. StuckJobs: the ids counted by the StuckJobs problem.</summary>
public sealed record PrinterQueue(string Name, string Port, string? DriverName, string? Processor, bool Offline, bool Paused, IReadOnlyList<uint> StuckJobs);

/// <summary>One physical printer or scanner (a multifunction device gives one of each). Device carries the hardware ids of every Windows
/// entry of it (DeviceIds). Complete: everything needed was read; false = "no problem found" proves nothing.</summary>
public sealed record DeviceState(string Id, UsbDevice Device, IReadOnlyList<string> DeviceIds, PrinterQueue? Queue,
    IReadOnlyList<DeviceProblem> Problems, bool Complete)
{
    public bool Healthy => Complete && Problems.Count == 0;
}

/// <summary>Reads the state of every USB printer/scanner; changes nothing. Slow (WMI): never on the UI thread. A source that cannot be read
/// gives no problem, only Complete = false.</summary>
public sealed class DeviceHealth(IWmi wmi, IRegistryReader reg, IEventLogReader events, string? repairFile = null, Func<DateTimeOffset>? clock = null)
{
    public const string Spooler = "Spooler", ScanService = "stisvc";
    const string EnumKey = @"SYSTEM\CurrentControlSet\Enum\";
    const string PrintLog = "Microsoft-Windows-PrintService/Admin";
    static readonly Guid NoContainer = new("00000000-0000-0000-ffff-ffffffffffff");
    static readonly TimeSpan EventWindow = TimeSpan.FromHours(24);
    static readonly TimeSpan StuckAfter = TimeSpan.FromMinutes(10);
    static readonly TimeSpan HungAfter = TimeSpan.FromMinutes(30);
    static readonly Regex UsbPort = new(@"^USB\d{3}$", RegexOptions.IgnoreCase);

    // JOB_STATUS_* bits of Win32_PrintJob.StatusMask.
    const uint JobPaused = 0x1, JobError = 0x2, JobDeleting = 0x4, JobPrinting = 0x10, JobBlocked = 0x200, JobDone = 0x80 | 0x100 | 0x1000 | 0x2000;

    readonly string _file = repairFile ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SecureInstaller", "device-repair.json");
    readonly Func<DateTimeOffset> _now = clock ?? (() => DateTimeOffset.Now);

    internal DateTimeOffset Now => _now();

    sealed record Job(string Queue, uint Id, uint Status, DateTime? Submitted);

    /// <summary>One entry per physical printer/scanner; null when Windows did not give the device list. Never throws.</summary>
    public List<DeviceState>? Read() => Read(null, null);

    /// <summary>For the device <paramref name="id"/>, print errors up to <paramref name="printErrorsSince"/> are left out: the repair just dealt with them.</summary>
    internal List<DeviceState>? Read(string? id, DateTimeOffset? printErrorsSince)
    {
        var devices = Try(() => UsbDevices.Read(wmi, withDrivers: false));
        if (devices is null) return null;
        if (devices.Count == 0) return new();

        var services = Try(() => wmi.Query($"SELECT Name, State, StartMode FROM Win32_Service WHERE Name = '{Spooler}' OR Name = '{ScanService}'"));
        var queues = Try(() => wmi.Query("SELECT Name, PortName, DriverName, PrintProcessor, WorkOffline, PrinterState, ExtendedPrinterStatus, Network, Default FROM Win32_Printer"));
        var jobs = ReadJobs();
        var errors = Try(() => events.ReadRecent(PrintLog, new[] { 215, 319, 320, 361, 365, 367, 372, 866 }, EventWindow));
        var repaired = LoadRepaired();

        return devices.GroupBy(d => IdOf(d, devices)).Select(g =>
        {
            // The USBPRINT child is the printer itself. Without it: a printer part in error explains why; a scanner with one working part works.
            var dev = g.OrderByDescending(d => IsUsbPrint(d.DeviceId)).ThenByDescending(d => d.Kind == DeviceKind.Printer ? d.ErrorCode != 0 : d.ErrorCode == 0).First();
            var members = g.OrderByDescending(d => d == dev).ToList();
            dev = dev with
            {
                Name = members.Select(d => d.Name).FirstOrDefault(n => n is not (UsbDevices.UnnamedPrinter or UsbDevices.UnnamedScanner)) ?? dev.Name,
                HardwareIds = members.SelectMany(d => d.HardwareIds).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                CompatibleIds = members.SelectMany(d => d.CompatibleIds).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            };
            var since = new[] { _now() - EventWindow, repaired.GetValueOrDefault(g.Key), g.Key == id ? printErrorsSince ?? default : default }.Max();
            return Judge(g.Key, dev, members.Select(d => d.DeviceId).ToList(), services, queues, jobs, errors, since);
        }).ToList();
    }

    DeviceState Judge(string id, UsbDevice dev, List<string> ids, IReadOnlyList<IReadOnlyDictionary<string, object?>>? services,
        IReadOnlyList<IReadOnlyDictionary<string, object?>>? queues, List<Job>? jobs, IReadOnlyList<EventRecordInfo>? errors, DateTimeOffset since)
    {
        var problems = new List<DeviceProblem>();
        void Add(ProblemKind kind, uint code = 0, int count = 0, int eventId = 0) => problems.Add(new(kind, dev.Kind, code, count, eventId));

        var printer = dev.Kind == DeviceKind.Printer;
        var service = services?.FirstOrDefault(r => string.Equals(Str(r, "Name"), printer ? Spooler : ScanService, StringComparison.OrdinalIgnoreCase));
        var (state, mode) = service is null ? (null, null) : (Str(service, "State"), Str(service, "StartMode"));
        var down = state is "Stopped" or "Stop Pending" or "Paused" or "Pause Pending";
        // stisvc starts on demand: stopped is how it normally looks.
        if (mode == "Disabled" || down && (printer || dev.ErrorCode is not (0 or 28 or -1))) Add(ProblemKind.ServiceStopped);

        switch (dev.ErrorCode)
        {
            case 0 or -1: break;
            case 28: Add(ProblemKind.NoDriver); break;
            case 22: Add(ProblemKind.Disabled); break;
            default: Add(ProblemKind.DeviceError, (uint)dev.ErrorCode); break;
        }

        var complete = dev.ErrorCode >= 0 && state != null && mode != null;
        if (!printer) return new(id, dev, ids, null, problems, complete);

        var row = down || queues is null ? null : QueueOf(dev, ids, queues);
        PrinterQueue? queue = null;
        if (row != null)
        {
            var name = Str(row, "Name")!;
            var offline = row.GetValueOrDefault("WorkOffline") as bool?;
            var paused = Str(row, "ExtendedPrinterStatus") == "8" || Str(row, "PrinterState") == "1";
            if (offline == true) Add(ProblemKind.Offline);
            if (paused) Add(ProblemKind.Paused);
            var stuck = Stuck(jobs?.Where(j => j.Queue.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList() ?? new(), held: paused || offline == true);
            if (stuck.Count > 0) Add(ProblemKind.StuckJobs, count: stuck.Count);
            queue = new(name, Str(row, "PortName") ?? "", Str(row, "DriverName"), Str(row, "PrintProcessor"), offline == true, paused, stuck);
            if (PrintError(queue, errors, since) is { } e) Add(ProblemKind.PrintError, e.Code, eventId: e.Id);
            complete &= offline != null;
        }
        // No queue on this printer's port (cable moved, queue deleted): nothing is known about printing.
        return new(id, dev, ids, queue, problems, complete && queue != null && jobs != null && errors != null);
    }

    // ---- one physical device

    string IdOf(UsbDevice d, List<UsbDevice> all)
    {
        if (Container(EnumKey + d.DeviceId) is { } box) return $"{d.Kind}|{box}";
        // No container: the instance id of a child without a serial number starts with its parent's ParentIdPrefix.
        if (!IsUsbPrint(d.DeviceId) && Str(EnumKey + d.DeviceId, "ParentIdPrefix") is { } prefix
            && all.FirstOrDefault(c => IsUsbPrint(c.DeviceId) && Instance(c.DeviceId).StartsWith(prefix + "&", StringComparison.OrdinalIgnoreCase)) is { } child
            && child.Kind == d.Kind) return IdOf(child, all);
        return $"{d.Kind}|{d.DeviceId}";
    }

    Guid? Container(string key) => Guid.TryParse(Str(key, "ContainerID"), out var g) && g != Guid.Empty && g != NoContainer ? g : null;
    string? Str(string key, string value) => reg.GetValue(RegistryHive.LocalMachine, RegistryView.Registry64, key, value) as string is { Length: > 0 } s ? s : null;
    static bool IsUsbPrint(string id) => id.StartsWith(@"USBPRINT\", StringComparison.OrdinalIgnoreCase);
    static string Instance(string id) => id[(id.LastIndexOf('\\') + 1)..];

    // ---- its print queue

    IReadOnlyDictionary<string, object?>? QueueOf(UsbDevice dev, List<string> ids, IReadOnlyList<IReadOnlyDictionary<string, object?>> queues)
    {
        var local = queues.Where(q => Str(q, "Name") != null && q.GetValueOrDefault("Network") is not true && !Str(q, "Name")!.StartsWith(@"\\"))
            .OrderByDescending(q => q.GetValueOrDefault("Default") is true).ToList();
        IEnumerable<string> Ports(IReadOnlyDictionary<string, object?> q) => (Str(q, "PortName") ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

        // USBPRINT\<model>\<parent prefix>&USB001
        var port = ids.Where(IsUsbPrint).Select(i => i[(i.LastIndexOf('&') + 1)..]).FirstOrDefault(p => UsbPort.IsMatch(p));
        if (port != null && local.FirstOrDefault(q => Ports(q).Contains(port, StringComparer.OrdinalIgnoreCase)) is { } exact) return exact;

        // A vendor port (DOT4_001…): Windows gives the queue's own entry the container of the printer. A USBnnn port other than ours is stale.
        var boxes = ids.Select(i => Container(EnumKey + i)).OfType<Guid>().ToHashSet();
        const string printEnum = EnumKey + @"SWD\PRINTENUM";
        var names = reg.GetSubKeyNames(RegistryHive.LocalMachine, RegistryView.Registry64, printEnum)
            .Where(k => Container($@"{printEnum}\{k}") is { } b && boxes.Contains(b))
            .Select(k => Str($@"{printEnum}\{k}", "FriendlyName")).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return local.FirstOrDefault(q => names.Contains(Str(q, "Name")!) && !Ports(q).Any(p => UsbPort.IsMatch(p)));
    }

    // ---- jobs

    List<Job>? ReadJobs() => Try(() => wmi.Query("SELECT Name, JobId, StatusMask, TimeSubmitted FROM Win32_PrintJob").Select(r =>
    {
        var name = Str(r, "Name") ?? "";        // "<queue>, <job id>"
        var comma = name.LastIndexOf(',');
        return new Job(comma < 0 ? name : name[..comma], Convert.ToUInt32(r["JobId"]), Convert.ToUInt32(r["StatusMask"] ?? 0u), Time(Str(r, "TimeSubmitted")));
    }).ToList());

    static DateTime? Time(string? dmtf)
    {
        try { return dmtf is null ? null : ManagementDateTimeConverter.ToDateTime(dmtf); }
        catch (Exception) { return null; }
    }

    static bool Printing(Job j) => (j.Status & JobPrinting) != 0 && (j.Status & (JobError | JobDeleting)) == 0;

    /// <summary>Jobs in error, one "printing" for too long, and those waiting too long while nothing prints. held: the queue itself is paused/offline, so waiting is expected.</summary>
    List<uint> Stuck(List<Job> jobs, bool held)
    {
        var open = jobs.Where(j => (j.Status & JobDone) == 0).ToList();
        var now = _now().LocalDateTime;
        var idle = !held && !open.Any(Printing);
        return open.Where(j => (j.Status & (JobError | JobBlocked)) != 0
            || !held && Printing(j) && now - j.Submitted > HungAfter
            || idle && (j.Status & JobPaused) == 0 && now - j.Submitted > StuckAfter).Select(j => j.Id).ToList();
    }

    /// <summary>Whether any queue is printing right now; null when the jobs cannot be read. except: jobs of one queue that do not count.</summary>
    internal bool? AnyPrinting((string Queue, IReadOnlyList<uint> Ids)? except = null) => ReadJobs()?.Any(j => Printing(j)
        && !(except is { } x && x.Ids.Contains(j.Id) && string.Equals(j.Queue, x.Queue, StringComparison.OrdinalIgnoreCase)));

    // ---- print errors

    /// <summary>The newest error of this queue. 808 (a plug-in module failed to load) names no printer, so it is not read.</summary>
    (uint Code, int Id)? PrintError(PrinterQueue q, IReadOnlyList<EventRecordInfo>? errors, DateTimeOffset since)
    {
        var now = _now().LocalDateTime;
        foreach (var e in (errors ?? Array.Empty<EventRecordInfo>()).OrderByDescending(e => e.TimeCreated))
        {
            // Dated ahead (the clock was wrong then): it would stay "new" until that day.
            if (e.TimeCreated <= since.LocalDateTime || e.TimeCreated > now) continue;
            bool Is(int index, string? name) => name != null && string.Equals(Prop(e, index)?.ToString()?.Trim(), name, StringComparison.OrdinalIgnoreCase);
            // Property positions: the event templates of Microsoft-Windows-PrintService.
            var (mine, code) = e.Id switch
            {
                215 => (Is(4, q.DriverName), Code(Prop(e, 9)) ?? Code(Prop(e, 10))),
                319 or 320 or 367 => (Is(0, q.Name), 0u),     // no code in these
                361 => (Is(0, q.Name), Code(Prop(e, 1))),
                365 => (Is(0, q.Processor), Code(Prop(e, 1))),
                372 => (Is(2, q.Name), Code(Prop(e, 9))),
                866 => (Is(0, q.Name), Code(Prop(e, 2))),
                _ => (false, (uint?)null),
            };
            if (mine && code is { } c) return (c, e.Id);
        }
        return null;
    }

    static object? Prop(EventRecordInfo e, int i) => i < e.Properties.Count ? e.Properties[i] : null;

    /// <summary>Null: no error (0), the document was cancelled (63, 1223), or not a number.</summary>
    static uint? Code(object? raw)
    {
        uint code;
        if (raw is int i) code = unchecked((uint)i);
        else
        {
            var s = raw?.ToString()?.Trim() ?? "";
            var hex = s.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
            if (!uint.TryParse(hex ? s[2..] : s, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture, out code)) return null;
        }
        if (code >> 16 == 0x8007) code &= 0xFFFF;   // HRESULT of a Windows error
        return code is 0 or 63 or 1223 ? null : code;
    }

    // ---- last successful repair per device

    Dictionary<string, DateTimeOffset> LoadRepaired()
    {
        try
        {
            // A date ahead of the clock (the clock was set back) would hide errors for as long.
            return JsonSerializer.Deserialize<Dictionary<string, DateTimeOffset>>(File.ReadAllText(_file))!.Where(kv => kv.Value <= _now()).ToDictionary(kv => kv.Key, kv => kv.Value);
        }
        catch (Exception) { return new(); }
    }

    internal void Repaired(string id, DateTimeOffset at)
    {
        try
        {
            var all = LoadRepaired().Where(kv => kv.Value > at - EventWindow).ToDictionary(kv => kv.Key, kv => kv.Value);
            all[id] = at;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_file))!);
            File.WriteAllText(_file, JsonSerializer.Serialize(all));
        }
        catch (Exception) { }   // the old error then shows again at the next look
    }

    static string? Str(IReadOnlyDictionary<string, object?> row, string key) => row.TryGetValue(key, out var v) && v?.ToString()?.Trim() is { Length: > 0 } s ? s : null;

    static T? Try<T>(Func<T?> read) where T : class
    {
        try { return read(); }
        catch (Exception) { return null; }
    }
}
