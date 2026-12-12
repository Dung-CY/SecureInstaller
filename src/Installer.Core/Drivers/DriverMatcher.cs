namespace Installer.Core.Drivers;

public static class DriverMatcher
{
    /// <summary>USB\Class_07… means "any printer", not this device: never used to pick or search a driver.</summary>
    public static bool IsClassId(string id) => id.StartsWith(@"USB\Class_", StringComparison.OrdinalIgnoreCase);

    /// <summary>Best vault driver for a device: an exact hardware ID (earlier in the device's list = more specific) beats a
    /// compatible ID; equal rank → newer DriverVer (date, then version). Class IDs are ignored. Null when none matches.</summary>
    public static DriverInfo? Best(UsbDevice d, IEnumerable<DriverInfo>? drivers)
    {
        var ids = d.HardwareIds.Concat(d.CompatibleIds).Where(i => !IsClassId(i)).ToList();
        return (drivers ?? Enumerable.Empty<DriverInfo>())
            .Select(drv => (drv, rank: ids.FindIndex(i => drv.HardwareIds.Contains(i, StringComparer.OrdinalIgnoreCase))))
            .Where(x => x.rank >= 0)
            .OrderBy(x => x.rank)
            .ThenByDescending(x => InfFile.SplitDriverVer(x.drv.DriverVer).Date)
            .ThenByDescending(x => InfFile.SplitDriverVer(x.drv.DriverVer).Version)
            .Select(x => x.drv).FirstOrDefault();
    }

    /// <summary>The plugged-in device a vault driver is installed for: one needing a driver whose best match it is. The printer part of a
    /// multifunction device goes first, so its new print queue becomes the default printer.</summary>
    public static UsbDevice? DeviceFor(string packageId, IEnumerable<UsbDevice> devices, IReadOnlyCollection<DriverInfo>? drivers) =>
        devices.Where(d => d.NeedsDriver && Best(d, drivers)?.PackageId == packageId).OrderBy(d => d.Kind != DeviceKind.Printer).FirstOrDefault();
}
