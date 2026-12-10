using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Installer.Core.Platform;

/// <summary>Makes a print queue the default of the Windows user signed in at this console session (the owner of
/// explorer.exe), with "Để Windows quản lý máy in mặc định" turned off.</summary>
public static class DefaultPrinter
{
    /// <returns>False when no signed-in user was found (nothing set).</returns>
    public static bool Set(string printer, string port) =>
        Set(printer, port, new RegistryWriter(), InteractiveSid, () => WindowsIdentity.GetCurrent().User?.Value, SetDefaultPrinter);

    internal static bool Set(string printer, string port, IRegistryWriter reg, Func<string?> userSid, Func<string?> processSid, Func<string, bool> winspool)
    {
        if (userSid() is not { Length: > 0 } sid) return false;
        var key = sid + @"\Software\Microsoft\Windows NT\CurrentVersion\Windows";
        reg.SetDword(RegistryHive.Users, RegistryView.Default, key, "LegacyDefaultPrinterMode", 1);
        reg.SetString(RegistryHive.Users, RegistryView.Default, key, "Device", $"{printer},winspool,{port}");
        // winspool acts on the calling user only; the registry above is what the other user's session reads.
        if (string.Equals(sid, processSid(), StringComparison.OrdinalIgnoreCase)) winspool(printer);
        return true;
    }

    static string? InteractiveSid()
    {
        var session = Process.GetCurrentProcess().SessionId;
        foreach (var p in Process.GetProcessesByName("explorer"))
            using (p)
                try
                {
                    if (p.SessionId != session) continue;
                    using var h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, p.Id);
                    if (h.IsInvalid || !OpenProcessToken(h, 0x8 /* TOKEN_QUERY */, out var token)) continue;
                    using (token)
                    using (var id = new WindowsIdentity(token.DangerousGetHandle()))
                        if (id.User?.Value is { } sid) return sid;
                }
                catch (Exception) { }
        return null;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);

    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetDefaultPrinter(string name);
}
