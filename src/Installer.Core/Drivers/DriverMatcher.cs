namespace Installer.Core.Drivers;

public static class DriverMatcher
{
    /// <summary>Best vault driver for a device: an exact hardware ID (earlier in the device's list = more specific) beats a
    /// compatible ID; equal rank → newer DriverVer (date, then version). Null when none matches.</summary>
    public static DriverInfo? Best(UsbDevice d, IEnumerable<DriverInfo>? drivers)
    {
        var ids = d.HardwareIds.Concat(d.CompatibleIds).ToList();
        return (drivers ?? Enumerable.Empty<DriverInfo>())
            .Select(drv => (drv, rank: ids.FindIndex(i => drv.HardwareIds.Contains(i, StringComparer.OrdinalIgnoreCase))))
            .Where(x => x.rank >= 0)
            .OrderBy(x => x.rank)
            .ThenByDescending(x => InfFile.SplitDriverVer(x.drv.DriverVer).Date)
            .ThenByDescending(x => InfFile.SplitDriverVer(x.drv.DriverVer).Version)
            .Select(x => x.drv).FirstOrDefault();
    }
}
