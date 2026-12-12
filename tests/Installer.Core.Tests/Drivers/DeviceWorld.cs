using System.IO;
using System.Management;
using Installer.Core.Drivers;
using Installer.Core.Platform;
using Installer.Core.Tests.Fakes;
using Microsoft.Win32;

namespace Installer.Core.Tests.Drivers;

/// <summary>A PC made of fakes: one healthy Canon printer on USB001 (the USB parent and its USBPRINT child share a container), both
/// services as Windows ships them. Tests break it; the repair platform fake changes it back.</summary>
sealed class DeviceWorld
{
    public const string Parent = @"USB\VID_04A9&PID_2676\SN1";
    public const string Child = @"USBPRINT\CANONLBP2900\7&1A2B&0&USB001";
    public const string Box = "{11111111-2222-3333-4444-555555555555}";
    public const string Log = "Microsoft-Windows-PrintService/Admin";
    public static readonly DateTimeOffset T0 = new(new DateTime(2026, 12, 12, 9, 0, 0, DateTimeKind.Local));

    public sealed class FakeEvents : IEventLogReader
    {
        public List<EventRecordInfo> Items { get; } = new();
        public bool Readable = true, Throws;
        public IReadOnlyList<EventRecordInfo> Read(string logName, int[] ids, int max = 2000) =>
            Throws ? throw new InvalidOperationException("log") : Items.Where(e => logName == Log && ids.Contains(e.Id)).OrderByDescending(e => e.TimeCreated).ToList();
        public IReadOnlyList<EventRecordInfo>? ReadRecent(string logName, int[] ids, TimeSpan window) => Readable ? Read(logName, ids) : null;
    }

    public FakeWmi Wmi { get; } = new();
    public FakeRegistry Reg { get; } = new();
    public FakeEvents Events { get; } = new();
    public DateTimeOffset Now = T0;
    public string File { get; } = Path.Combine(Path.GetTempPath(), "SI_health_" + Guid.NewGuid().ToString("N") + ".json");

    public List<Dictionary<string, object?>> Devices => Wmi.Rows["Win32_PnPEntity"];
    public List<Dictionary<string, object?>> Printers => Wmi.Rows["Win32_Printer"];
    public List<Dictionary<string, object?>> Jobs => Wmi.Rows["Win32_PrintJob"];
    public Dictionary<string, object?> Spooler, Stisvc;

    public DeviceWorld()
    {
        Wmi.Rows["Win32_PnPEntity"] = new();
        Wmi.Rows["Win32_Printer"] = new();
        Wmi.Rows["Win32_PrintJob"] = new();
        Spooler = new() { ["Name"] = "Spooler", ["State"] = "Running", ["StartMode"] = "Auto" };
        Stisvc = new() { ["Name"] = "stisvc", ["State"] = "Stopped", ["StartMode"] = "Manual" };
        Wmi.Rows["Win32_Service"] = new() { Spooler, Stisvc };
        AddPrinter(Parent, Child, Box, "Canon LBP2900", "USB001");
    }

    public DeviceHealth Health() => new(Wmi, Reg, Events, File, () => Now);

    public Dictionary<string, object?> AddDevice(string id, string? box, string cls, string[] hw, string[] compat, int code = 0, string name = "X")
    {
        var row = new Dictionary<string, object?>
        {
            ["DeviceID"] = id, ["Name"] = name, ["PNPClass"] = cls, ["HardwareID"] = hw, ["CompatibleID"] = compat, ["ConfigManagerErrorCode"] = (uint)code,
        };
        Devices.Add(row);
        Reg.AddKey(RegistryHive.LocalMachine, RegistryView.Registry64, @"SYSTEM\CurrentControlSet\Enum\" + id, new() { ["ContainerID"] = box });
        return row;
    }

    public void AddPrinter(string parent, string child, string? box, string name, string port)
    {
        var vp = parent.Split('\\')[1];
        AddDevice(parent, box, "USB", new[] { @"USB\" + vp }, new[] { @"USB\Class_07&SubClass_01&Prot_02", @"USB\Class_07" }, name: "USB Printing Support");
        AddDevice(child, box, "Printer", new[] { @"USBPRINT\" + child.Split('\\')[1] }, new[] { $"1284_CID_X;MFG:{name.Split(' ')[0]};MDL:{name.Split(' ')[1]};" }, name: name);
        AddQueue(name, port);
    }

    public Dictionary<string, object?> AddQueue(string name, string port, bool isDefault = false)
    {
        var q = new Dictionary<string, object?>
        {
            ["Name"] = name, ["PortName"] = port, ["DriverName"] = name + " CAPT", ["PrintProcessor"] = "winprint", ["WorkOffline"] = false,
            ["PrinterState"] = 0u, ["ExtendedPrinterStatus"] = (ushort)2, ["Network"] = false, ["Default"] = isDefault,
        };
        Printers.Add(q);
        return q;
    }

    public Dictionary<string, object?> Device(string id) => Devices.Single(d => (string)d["DeviceID"]! == id);

    public void AddJob(string queue, uint id, uint status, TimeSpan age) => Jobs.Add(new()
    {
        ["Name"] = $"{queue}, {id}", ["JobId"] = id, ["StatusMask"] = status,
        ["TimeSubmitted"] = ManagementDateTimeConverter.ToDmtfDateTime((Now - age).LocalDateTime),
    });

    public void AddEvent(int id, TimeSpan age, params object?[] props) => Events.Items.Add(new(id, (Now - age).LocalDateTime, props));

    public void Failed(string printer, object code, TimeSpan age) =>
        AddEvent(372, age, "Doc", "user", printer, "RAW", "1", "0", "1", "0", @"\\PC", code, "text");
}

/// <summary>Writes down every change and makes it in the DeviceWorld, unless told to fail.</summary>
sealed class FakeRepairPlatform(DeviceWorld w) : IDeviceRepairPlatform
{
    public List<string> Calls { get; } = new();
    public Dictionary<string, Exception> Fails { get; } = new();
    public Action<string>? OnCall;
    public TaskCompletionSource? Hang;
    public int CodeAfterRestart;
    public bool KeepJobs;
    /// <summary>Windows takes the delete, yet the job stays listed as it was.</summary>
    public bool IgnoreDelete;

    void Do(string call, Action change)
    {
        Calls.Add(call);
        OnCall?.Invoke(call);
        if (Fails.TryGetValue(call.Split(' ')[0], out var ex)) throw ex;
        change();
    }

    Dictionary<string, object?> Service(string n) => n == "Spooler" ? w.Spooler : w.Stisvc;
    Dictionary<string, object?> Queue(string n) => w.Printers.Single(p => (string)p["Name"]! == n);

    public async Task StartServiceAsync(string name, CancellationToken ct)
    {
        if (Hang != null) { Calls.Add("hang"); await Hang.Task.WaitAsync(ct); }
        Do("start " + name, () =>
        {
            Service(name)["State"] = "Running";
            if ((string)Service(name)["StartMode"]! == "Disabled") Service(name)["StartMode"] = name == "Spooler" ? "Auto" : "Manual";
        });
    }

    public Task RestartServiceAsync(string name, CancellationToken ct)
    {
        Do("restart " + name, () => Service(name)["State"] = "Running");
        return Hang?.Task ?? Task.CompletedTask;
    }

    public void EnableDevice(string id) => Do("enable " + id, () => w.Device(id)["ConfigManagerErrorCode"] = 0u);
    public void RestartDevice(string id) => Do("device " + id, () => w.Device(id)["ConfigManagerErrorCode"] = (uint)CodeAfterRestart);
    public void SetOnline(string p) => Do("online " + p, () => Queue(p)["WorkOffline"] = false);
    public void Resume(string p) => Do("resume " + p, () => { Queue(p)["PrinterState"] = 0u; Queue(p)["ExtendedPrinterStatus"] = (ushort)2; });
    public void DeleteJob(string p, uint id) => Do($"job {p} {id}", () =>
    {
        if (IgnoreDelete) return;
        if (!KeepJobs) w.Jobs.RemoveAll(j => (uint)j["JobId"]! == id);
        else foreach (var j in w.Jobs.Where(j => (uint)j["JobId"]! == id)) j["StatusMask"] = (uint)j["StatusMask"]! | 0x4;   // as Windows: "deleting"
    });
}
