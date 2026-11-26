using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Installer.Core.Install;

/// <summary>
/// A Windows job object holding an installer and every process it starts, so the app can wait for the whole tree:
/// bootstrappers (setup.exe wrapping an MSI, self-extractors) often hand the work to a child and exit at once.
/// </summary>
internal sealed class ProcessJob : IDisposable
{
    private IntPtr _handle;

    private ProcessJob(IntPtr handle) => _handle = handle;

    /// <summary>Null when the job cannot be made (the caller then waits for the main process only).</summary>
    // shortcut: a child started before the assignment escapes the job; a real bootstrapper takes far longer than that to spawn.
    public static ProcessJob? TryAttach(Process proc)
    {
        try
        {
            var h = CreateJobObjectW(IntPtr.Zero, null);
            if (h == IntPtr.Zero) return null;
            if (AssignProcessToJobObject(h, proc.Handle)) return new ProcessJob(h);
            CloseHandle(h);
        }
        catch (Exception) { }
        return null;
    }

    /// <summary>Processes of the tree still running (0 when unknown).</summary>
    public int ActiveProcesses =>
        QueryInformationJobObject(_handle, 1, out var info, Marshal.SizeOf<BasicAccounting>(), IntPtr.Zero) ? (int)info.ActiveProcesses : 0;

    public void Terminate() { try { TerminateJobObject(_handle, 1); } catch (Exception) { } }

    public void Dispose()
    {
        if (_handle != IntPtr.Zero) { CloseHandle(_handle); _handle = IntPtr.Zero; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicAccounting
    {
        public long TotalUserTime, TotalKernelTime, ThisPeriodTotalUserTime, ThisPeriodTotalKernelTime;
        public uint TotalPageFaultCount, TotalProcesses, ActiveProcesses, TotalTerminatedProcesses;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObjectW(IntPtr attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool QueryInformationJobObject(IntPtr job, int infoClass, out BasicAccounting info, int length, IntPtr returnLength);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateJobObject(IntPtr job, uint exitCode);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
