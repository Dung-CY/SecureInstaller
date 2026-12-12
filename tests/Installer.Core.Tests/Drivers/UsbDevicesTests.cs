using Installer.Core.Drivers;
using Installer.Core.Tests.Fakes;
using Xunit;

namespace Installer.Core.Tests.Drivers;

public class UsbDevicesTests
{
    static Dictionary<string, object?> Dev(string id, string? name, string? cls, string[] hw, string[] compat, int code) => new()
    {
        ["DeviceID"] = id, ["Name"] = name, ["PNPClass"] = cls, ["HardwareID"] = hw, ["CompatibleID"] = compat,
        ["ConfigManagerErrorCode"] = (uint)code,
    };

    static FakeWmi Wmi(params Dictionary<string, object?>[] devs) => new(new() { ["Win32_PnPEntity"] = devs.ToList() });

    [Fact]
    public void Printer_with_code_28_found_with_1284_name()
    {
        var wmi = Wmi(Dev(@"USBPRINT\CANONLBP2900287A\7&1", null, null,
            new[] { @"USBPRINT\CanonLBP2900287A", "CanonLBP2900287A" },
            new[] { "1284_CID_CANONLBP2900;MFG:Canon;MDL:LBP2900;CMD:CAPT;" }, 28));
        var d = Assert.Single(UsbDevices.Scan(wmi));
        Assert.Equal("Canon LBP2900", d.Name);
        Assert.Equal(DeviceKind.Printer, d.Kind);
        Assert.Equal(@"USBPRINT\CanonLBP2900287A", d.Key);
        Assert.True(d.NeedsDriver);
    }

    [Fact]
    public void Working_device_without_error_not_needs_driver()
    {
        var wmi = Wmi(Dev(@"USB\VID_03F0&PID_2B17&MI_00\6&1", "HP LaserJet 1020", "Printer",
            new[] { @"USB\VID_03F0&PID_2B17&REV_0100&MI_00", @"USB\VID_03F0&PID_2B17&MI_00" }, new[] { @"USB\Class_07&SubClass_01&Prot_02" }, 0));
        wmi.Rows["Win32_PnPSignedDriver"] = new() { new()
        {
            ["DeviceID"] = @"USB\VID_03F0&PID_2B17&MI_00\6&1", ["DriverProviderName"] = "HP", ["DriverVersion"] = "6.2.1.0",
            ["InfName"] = "oem12.inf", ["Signer"] = "Microsoft Windows Hardware Compatibility Publisher",
        } };
        var d = Assert.Single(UsbDevices.Scan(wmi));
        Assert.False(d.NeedsDriver);
        Assert.Equal("VID_03F0&PID_2B17", d.Key);
        Assert.Equal(("HP", "6.2.1.0", "oem12.inf"), (d.Provider, d.DriverVer, d.InfName));
    }

    [Fact]
    public void Class_FF_alone_ignored()
    {
        var wmi = Wmi(Dev(@"USB\VID_04A9&PID_176D&MI_01\6&2", "Unknown device", null,
            new[] { @"USB\VID_04A9&PID_176D&MI_01" }, new[] { @"USB\Class_FF&SubClass_FF&Prot_FF", @"USB\Class_FF" }, 28));
        Assert.Empty(UsbDevices.Scan(wmi));
    }

    [Fact]
    public void Mfp_scan_part_class_FF_joins_working_printer_sibling()
    {
        var wmi = Wmi(
            Dev(@"USB\VID_04A9&PID_176D&MI_00\6&1", "Canon MF3010", "Printer",
                new[] { @"USB\VID_04A9&PID_176D&MI_00" }, new[] { @"USB\Class_07&SubClass_01&Prot_02", @"USB\Class_07" }, 0),
            Dev(@"USB\VID_04A9&PID_176D&MI_01\6&2", "Unknown device", null,
                new[] { @"USB\VID_04A9&PID_176D&REV_0100&MI_01", @"USB\VID_04A9&PID_176D&MI_01" }, new[] { @"USB\Class_FF" }, 28));
        var scan = Assert.Single(UsbDevices.Scan(wmi), d => d.NeedsDriver);
        Assert.Equal(DeviceKind.Scanner, scan.Kind);
        Assert.Equal("Canon MF3010 (scan)", scan.Name);
        Assert.Equal("VID_04A9&PID_176D", scan.Key);
    }

    [Fact]
    public void Wmi_throwing_returns_empty()
    {
        var wmi = Wmi();
        wmi.Throws.Add("Win32_PnPEntity");
        Assert.Empty(UsbDevices.Scan(wmi));
    }

    [Fact]
    public void Webcam_of_class_Image_is_not_a_scanner()
    {
        var wmi = Wmi(Dev(@"USB\VID_046D&PID_0825&MI_00\6&1", "HD Webcam", "Image",
            new[] { @"USB\VID_046D&PID_0825&MI_00" }, new[] { @"USB\Class_0e&SubClass_01&Prot_00" }, 0));
        Assert.Empty(UsbDevices.Scan(wmi));
    }

    [Fact]
    public void Unnamed_scanner_gets_placeholder_name()
    {
        var wmi = Wmi(Dev(@"USB\VID_1234&PID_0001\5&1", "USB Device", "Image",
            new[] { @"USB\VID_1234&PID_0001" }, new[] { @"USB\Class_06&SubClass_01" }, 28));
        Assert.Equal("Máy scan (chưa rõ tên)", Assert.Single(UsbDevices.Scan(wmi)).Name);
    }

    [Fact]
    public void Unreadable_code_is_not_a_working_device_and_a_failed_driver_list_loses_no_device()
    {
        var d = Dev(@"USB\VID_1234&PID_0001\5&1", "Scan", "Image", new[] { @"USB\VID_1234&PID_0001" }, new[] { @"USB\Class_06" }, 0);
        d["ConfigManagerErrorCode"] = null;
        var wmi = Wmi(d);
        wmi.Throws.Add("Win32_PnPSignedDriver");
        var found = Assert.Single(UsbDevices.Scan(wmi));
        Assert.Equal(-1, found.ErrorCode);
        Assert.False(found.NeedsDriver);
    }
}
