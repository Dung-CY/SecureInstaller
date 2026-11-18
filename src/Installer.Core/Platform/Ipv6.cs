using Microsoft.Win32;

namespace Installer.Core.Platform;

/// <summary>AlreadyDisabled: IPv6 was off before. Disabled: this run turned it off (takes effect after a restart).
/// AdaptersUnchecked: the per-adapter "IPv6" box was also unticked (takes effect at once).</summary>
public sealed record Ipv6Result(bool AlreadyDisabled, bool Disabled, bool AdaptersUnchecked = false);

public interface IIpv6
{
    Ipv6Result Disable();
}

/// <summary>
/// Disables IPv6 via DisabledComponents = 0xFF (Microsoft's documented value: all IPv6 components off except loopback).
/// Takes effect after a restart. Never throws.
/// </summary>
public sealed class Ipv6Control : IIpv6
{
    private const string Path = @"SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters";
    private const int DisableAll = 0xFF;

    public Ipv6Result Disable()
    {
        bool already, set = false;
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(Path, writable: true)
                          ?? Registry.LocalMachine.CreateSubKey(Path);
            already = k?.GetValue("DisabledComponents") is int v && v == DisableAll;
            if (!already) { k!.SetValue("DisabledComponents", DisableAll, RegistryValueKind.DWord); set = true; }
        }
        catch (Exception) { return new Ipv6Result(false, false); }
        // Also untick "Internet Protocol Version 6" on the physical NICs only (not VPN/virtual adapters).
        // DisabledComponents leaves that box ticked, so this is only for a visible confirmation; always attempted.
        return new Ipv6Result(already, set, UncheckAdapterBindings());
    }

    private static bool UncheckAdapterBindings()
    {
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command " +
                            "\"Get-NetAdapter -Physical | Disable-NetAdapterBinding -ComponentID ms_tcpip6 -ErrorAction SilentlyContinue\"",
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
            });
            if (p is null) return false;
            if (!p.WaitForExit(30000)) { try { p.Kill(entireProcessTree: true); } catch { } return false; }
            return p.ExitCode == 0;
        }
        catch (Exception) { return false; }
    }
}
