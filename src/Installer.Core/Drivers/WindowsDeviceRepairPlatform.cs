using System.ComponentModel;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using Installer.Core.Errors;
using Microsoft.Win32.SafeHandles;

namespace Installer.Core.Drivers;

/// <summary>The real repair actions: service control manager, cfgmgr32 (devices) and winspool (queues and jobs). Needs an elevated process.</summary>
public sealed class WindowsDeviceRepairPlatform : IDeviceRepairPlatform
{
    static readonly TimeSpan ServiceWait = TimeSpan.FromSeconds(30);
    static readonly TimeSpan StopWait = TimeSpan.FromMinutes(10);
    static readonly TimeSpan ServicePoll = TimeSpan.FromMilliseconds(250);

    // ---- services

    /// <summary>One service; Status is read fresh every time.</summary>
    internal interface IService
    {
        ServiceControllerStatus Status { get; }
        void Stop();
        void Start();
        void Continue();
    }

    sealed class Service(ServiceController sc) : IService
    {
        public ServiceControllerStatus Status { get { sc.Refresh(); return sc.Status; } }
        // stopDependentServices false: no other service is ever stopped; Windows refuses instead when one depends on it.
        public void Stop() => sc.Stop(false);
        public void Start() => sc.Start();
        public void Continue() => sc.Continue();
    }

    public Task StartServiceAsync(string name, CancellationToken ct) => WithService(name, sc =>
    {
        if (sc.StartType == ServiceStartMode.Disabled)
        {
            // Windows' defaults: Spooler automatic, stisvc manual (trigger start).
            var start = name == DeviceHealth.Spooler ? 2u /* SERVICE_AUTO_START */ : 3u /* SERVICE_DEMAND_START */;
            Check(ChangeServiceConfig(sc.ServiceHandle, NoChange, start, NoChange, null, null, IntPtr.Zero, null, null, null, null));
        }
        return StartAsync(new Service(sc), Task.Delay, ct);
    });

    public Task RestartServiceAsync(string name, CancellationToken ct) => WithService(name, sc => RestartAsync(new Service(sc), Task.Delay, ct));

    internal static async Task RestartAsync(IService s, Func<TimeSpan, CancellationToken, Task> delay, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (s.Status is not (ServiceControllerStatus.Stopped or ServiceControllerStatus.StopPending)) s.Stop();
        // From here on the service must come back, cancelled or not, however slowly it stops: the repair may have given up on this step long before.
        await WaitAsync(s, ServiceControllerStatus.Stopped, StopWait, delay, CancellationToken.None).ConfigureAwait(false);
        await StartAsync(s, delay, CancellationToken.None).ConfigureAwait(false);
    }

    static async Task StartAsync(IService s, Func<TimeSpan, CancellationToken, Task> delay, CancellationToken ct)
    {
        if (s.Status == ServiceControllerStatus.StopPending) await WaitAsync(s, ServiceControllerStatus.Stopped, ServiceWait, delay, ct).ConfigureAwait(false);
        if (s.Status == ServiceControllerStatus.Paused) s.Continue();
        else if (s.Status == ServiceControllerStatus.Stopped) s.Start();
        if (!await WaitAsync(s, ServiceControllerStatus.Running, ServiceWait, delay, ct).ConfigureAwait(false)) throw new UserMessageException(Strings.RepairServiceStuck);
    }

    static async Task<bool> WaitAsync(IService s, ServiceControllerStatus wanted, TimeSpan limit, Func<TimeSpan, CancellationToken, Task> delay, CancellationToken ct)
    {
        for (var waited = TimeSpan.Zero; s.Status != wanted; waited += ServicePoll)
        {
            if (waited >= limit) return false;
            await delay(ServicePoll, ct).ConfigureAwait(false);
        }
        return true;
    }

    static async Task WithService(string name, Func<ServiceController, Task> act)
    {
        if (name is not (DeviceHealth.Spooler or DeviceHealth.ScanService)) throw new ArgumentOutOfRangeException(nameof(name));
        using var sc = new ServiceController(name);
        try { await act(sc).ConfigureAwait(false); }
        catch (InvalidOperationException ex) when (ex.InnerException is Win32Exception w) { throw Refused(w.NativeErrorCode); }
    }

    // ---- devices

    public void EnableDevice(string deviceId)
    {
        if (CM_Enable_DevNode(Locate(deviceId), 0) is var cr and not 0) throw Refused(cr);
    }

    public void RestartDevice(string deviceId)
    {
        var dev = Locate(deviceId);
        var hasParent = CM_Get_Parent(out var parent, dev, 0) == 0;
        var off = CM_Disable_DevNode(dev, 0x4 /* CM_DISABLE_UI_NOT_OK; not PERSIST: a restart of the PC would bring it back */);
        // Always enabled again, also after a refused disable (a partly done one leaves the device waiting).
        var on = CM_Enable_DevNode(dev, 0);
        if (on != 0)
        {
            Thread.Sleep(1000);
            on = CM_Enable_DevNode(dev, 0);
        }
        EnableLoadDriverPrivilege();    // asked for by CM_Reenumerate_DevNode
        var found = hasParent ? CM_Reenumerate_DevNode(parent, 0x1 /* CM_REENUMERATE_SYNCHRONOUS */) : 1u;
        if (off == 0 && on != 0) throw new UserMessageException(Strings.RepairStillDisabled);
        if (off != 0 && found != 0) throw Refused(off);
    }

    static uint Locate(string deviceId) => CM_Locate_DevNode(out var dev, deviceId, 0) is var cr and not 0 ? throw Refused(cr) : dev;

    static void EnableLoadDriverPrivilege()
    {
        if (!OpenProcessToken(GetCurrentProcess(), 0x28 /* TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY */, out var token)) return;
        using (token)
        {
            if (!LookupPrivilegeValue(null, "SeLoadDriverPrivilege", out var luid)) return;
            var tp = new TokenPrivileges { Count = 1, Luid = luid, Attributes = 0x2 /* SE_PRIVILEGE_ENABLED */ };
            AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
        }
    }

    // ---- print queues

    public void SetOnline(string printer) => WithPrinter(printer, h =>
    {
        GetPrinter(h, 5, IntPtr.Zero, 0, out var size);
        if (size == 0) Check(false);
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            Check(GetPrinter(h, 5, buffer, size, out _));
            // PRINTER_INFO_5: name, port, Attributes, two unused time-outs. Only the WORK_OFFLINE bit changes.
            var at = 2 * IntPtr.Size;
            Marshal.WriteInt32(buffer, at, Marshal.ReadInt32(buffer, at) & ~0x400);
            Check(SetPrinter(h, 5, buffer, 0));
        }
        finally { Marshal.FreeHGlobal(buffer); }
    });

    public void Resume(string printer) => WithPrinter(printer, h => Check(SetPrinter(h, 0, IntPtr.Zero, 2 /* PRINTER_CONTROL_RESUME */)));

    public void DeleteJob(string printer, uint jobId) => WithPrinter(printer, h =>
    {
        // 87: the job is already gone.
        if (!SetJob(h, jobId, 0, IntPtr.Zero, 5 /* JOB_CONTROL_DELETE */) && Marshal.GetLastWin32Error() is var e and not 87) throw Refused((uint)e);
    });

    static void WithPrinter(string printer, Action<IntPtr> act)
    {
        var rights = new PrinterDefaults { DesiredAccess = 0x4 | 0x8 /* PRINTER_ACCESS_ADMINISTER | PRINTER_ACCESS_USE */ };
        Check(OpenPrinter(printer, out var h, ref rights));
        try { act(h); }
        finally { ClosePrinter(h); }
    }

    static void Check(bool ok)
    {
        if (!ok) throw Refused(Marshal.GetLastWin32Error());
    }

    static UserMessageException Refused(int code) => Refused((uint)code);
    static UserMessageException Refused(uint code) => new(string.Format(Strings.RepairRefused, "0x" + code.ToString("X")));

    // ---- Windows

    const uint NoChange = 0xFFFFFFFF;

    [StructLayout(LayoutKind.Sequential)]
    struct PrinterDefaults { public IntPtr DataType, DevMode; public uint DesiredAccess; }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct TokenPrivileges { public uint Count; public long Luid; public uint Attributes; }

    [DllImport("advapi32.dll", EntryPoint = "ChangeServiceConfigW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool ChangeServiceConfig(SafeHandle service, uint serviceType, uint startType, uint errorControl, string? path, string? group,
        IntPtr tag, string? dependencies, string? account, string? password, string? displayName);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Locate_DevNodeW", CharSet = CharSet.Unicode)]
    static extern uint CM_Locate_DevNode(out uint dev, string deviceId, uint flags);
    [DllImport("cfgmgr32.dll")] static extern uint CM_Get_Parent(out uint parent, uint dev, uint flags);
    [DllImport("cfgmgr32.dll")] static extern uint CM_Disable_DevNode(uint dev, uint flags);
    [DllImport("cfgmgr32.dll")] static extern uint CM_Enable_DevNode(uint dev, uint flags);
    [DllImport("cfgmgr32.dll")] static extern uint CM_Reenumerate_DevNode(uint dev, uint flags);

    [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool OpenPrinter(string name, out IntPtr printer, ref PrinterDefaults defaults);
    [DllImport("winspool.drv", SetLastError = true)] static extern bool ClosePrinter(IntPtr printer);
    [DllImport("winspool.drv", EntryPoint = "GetPrinterW", SetLastError = true)]
    static extern bool GetPrinter(IntPtr printer, uint level, IntPtr buffer, uint size, out uint needed);
    [DllImport("winspool.drv", EntryPoint = "SetPrinterW", SetLastError = true)]
    static extern bool SetPrinter(IntPtr printer, uint level, IntPtr info, uint command);
    [DllImport("winspool.drv", EntryPoint = "SetJobW", SetLastError = true)]
    static extern bool SetJob(IntPtr printer, uint jobId, uint level, IntPtr info, uint command);

    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll", EntryPoint = "LookupPrivilegeValueW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool LookupPrivilegeValue(string? system, string name, out long luid);
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool AdjustTokenPrivileges(SafeAccessTokenHandle token, bool disableAll, ref TokenPrivileges state, uint size, IntPtr previous, IntPtr needed);
}
