using Installer.Core.Drivers;
using Xunit;

namespace Installer.Core.Tests.Drivers;

public class DriverMatcherTests
{
    static DriverInfo Drv(string id, string ver, params string[] hw) =>
        new(id, id, "Printer", "HP", ver, hw.ToList(), new() { id }, "00", "MS");

    static readonly UsbDevice Dev = new(@"USB\VID_03F0&PID_2B17\1", "VID_03F0&PID_2B17", DeviceKind.Printer, "HP",
        new() { @"USB\VID_03F0&PID_2B17&REV_0100", @"USB\VID_03F0&PID_2B17" }, new() { "HPLaserJet1020", @"USB\Class_07&SubClass_01", @"USB\Class_07" }, 28);

    [Fact]
    public void Exact_hwid_beats_newer_compatible()
    {
        var exact = Drv("drv-a", "01/01/2015,1.0", @"usb\vid_03f0&pid_2b17");
        var compat = Drv("drv-b", "01/01/2024,9.0", "HPLASERJET1020");
        Assert.Equal("drv-a", DriverMatcher.Best(Dev, new[] { compat, exact })?.PackageId);
    }

    [Fact]
    public void Earlier_hwid_beats_later_hwid()
    {
        var specific = Drv("drv-a", "01/01/2015,1.0", @"USB\VID_03F0&PID_2B17&REV_0100");
        var general = Drv("drv-b", "01/01/2024,9.0", @"USB\VID_03F0&PID_2B17");
        Assert.Equal("drv-a", DriverMatcher.Best(Dev, new[] { general, specific })?.PackageId);
    }

    [Fact]
    public void Same_rank_newer_driverver_wins()
    {
        var old = Drv("drv-a", "01/01/2020,1.0", @"USB\VID_03F0&PID_2B17");
        var newer = Drv("drv-b", "03/01/2022,1.0", @"USB\VID_03F0&PID_2B17");
        Assert.Equal("drv-b", DriverMatcher.Best(Dev, new[] { old, newer })?.PackageId);
    }

    [Fact]
    public void Class_generic_driver_matches_no_device()
    {
        Assert.Null(DriverMatcher.Best(Dev, new[] { Drv("drv-a", "01/01/2024,9.0", @"usb\class_07", @"USB\CLASS_07&SUBCLASS_01") }));
        // and a device that lists a class ID first still gets its own driver
        var own = Drv("drv-b", "01/01/2015,1.0", @"USB\VID_03F0&PID_2B17", @"USB\CLASS_07");
        var odd = Dev with { HardwareIds = new() { @"USB\Class_07", @"USB\VID_03F0&PID_2B17" } };
        Assert.Equal("drv-b", DriverMatcher.Best(odd, new[] { Drv("drv-a", "01/01/2024,9.0", @"USB\CLASS_07"), own })?.PackageId);
    }

    [Fact]
    public void No_match_returns_null()
    {
        Assert.Null(DriverMatcher.Best(Dev, new[] { Drv("drv-a", "01/01/2020,1.0", @"USB\VID_9999&PID_0001") }));
    }

    [Fact]
    public void The_printer_part_of_a_multifunction_device_is_installed_for()
    {
        var drv = Drv("drv-a", "01/01/2020,1.0", @"USB\VID_03F0&PID_2B17");
        var scan = Dev with { DeviceId = "scan", Kind = DeviceKind.Scanner, ErrorCode = 28 };
        var print = Dev with { DeviceId = "print", Kind = DeviceKind.Printer, ErrorCode = 28 };
        var working = print with { DeviceId = "works", ErrorCode = 0 };
        Assert.Equal("print", DriverMatcher.DeviceFor("drv-a", new[] { working, scan, print }, new[] { drv })?.DeviceId);
        Assert.Equal("scan", DriverMatcher.DeviceFor("drv-a", new[] { working, scan }, new[] { drv })?.DeviceId);
        Assert.Null(DriverMatcher.DeviceFor("drv-b", new[] { scan, print }, new[] { drv }));
    }
}
