using Microsoft.Win32;

namespace Installer.Core.Platform;

/// <summary>AlreadyDisabled: IPv6 was off before. Disabled: this run turned it off (takes effect after a restart).</summary>
public sealed record Ipv6Result(bool AlreadyDisabled, bool Disabled);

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
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(Path, writable: true)
                          ?? Registry.LocalMachine.CreateSubKey(Path);
            if (k?.GetValue("DisabledComponents") is int v && v == DisableAll) return new Ipv6Result(true, false);
            k!.SetValue("DisabledComponents", DisableAll, RegistryValueKind.DWord);
            return new Ipv6Result(false, true);
        }
        catch (Exception) { return new Ipv6Result(false, false); }
    }
}
