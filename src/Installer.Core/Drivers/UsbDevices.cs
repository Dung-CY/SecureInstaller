using System.Text.RegularExpressions;
using Installer.Core.Platform;

namespace Installer.Core.Drivers;

public enum DeviceKind { Printer, Scanner }

/// <summary>A USB printer/scanner seen by WMI. Key: the USBPRINT\… id when present, else VID_xxxx&amp;PID_yyyy.
/// ErrorCode: -1 = Windows gave none.
/// Provider/DriverVer/InfName/Signer come from Win32_PnPSignedDriver for a device that has a driver.</summary>
public record UsbDevice(string DeviceId, string Key, DeviceKind Kind, string Name, List<string> HardwareIds, List<string> CompatibleIds,
    int ErrorCode, string? Provider = null, string? DriverVer = null, string? InfName = null, string? Signer = null)
{
    public bool NeedsDriver => ErrorCode == 28;
}

public static class UsbDevices
{
    public const string UnnamedPrinter = "Máy in (chưa rõ tên)";
    public const string UnnamedScanner = "Máy scan (chưa rõ tên)";

    // Names Windows gives a device it has no real driver for; useless to the admin.
    static readonly string[] Generic = { "USB Printing Support", "USB Composite Device", "Unknown device", "USB Device", "Thiết bị không xác định" };
    static readonly Regex VidPid = new(@"VID_[0-9A-F]{4}&PID_[0-9A-F]{4}", RegexOptions.IgnoreCase);
    static readonly Regex Ieee1284 = new(@"(?:MFG|MANUFACTURER):([^;]+);.*?(?:MDL|MODEL):([^;]+)", RegexOptions.IgnoreCase);

    public static List<UsbDevice> Scan(IWmi wmi)
    {
        try { return Read(wmi, withDrivers: true); }
        catch { return new(); }
    }

    /// <summary>Throws when Windows does not give the device list. withDrivers: also provider/version/INF (slow).</summary>
    internal static List<UsbDevice> Read(IWmi wmi, bool withDrivers)
    {
        var signed = Array.Empty<IReadOnlyDictionary<string, object?>>() as IReadOnlyList<IReadOnlyDictionary<string, object?>>;
        if (withDrivers)
            try { signed = wmi.Query("SELECT DeviceID, DriverProviderName, DriverVersion, InfName, Signer FROM Win32_PnPSignedDriver WHERE DeviceID LIKE 'USB%'"); }
            catch (Exception) { }   // the devices still count without their driver's version
        var drivers = signed
            .Where(r => Str(r, "DeviceID") != null)
            .GroupBy(r => Str(r, "DeviceID")!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var raw = wmi.Query("SELECT DeviceID, Name, PNPClass, HardwareID, CompatibleID, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE Present = TRUE AND DeviceID LIKE 'USB%'")
            .Select(r => (Row: r, Id: Str(r, "DeviceID"), Hw: Arr(r, "HardwareID"), Compat: Arr(r, "CompatibleID"),
                Code: int.TryParse(Str(r, "ConfigManagerErrorCode"), out var c) ? c : -1))
            .Where(x => x.Id != null).ToList();

        var found = new List<UsbDevice>();
        foreach (var x in raw)
        {
            if (KindOf(x.Hw, x.Compat, Str(x.Row, "PNPClass")) is not { } kind) continue;
            drivers.TryGetValue(x.Id!, out var drv);
            found.Add(new UsbDevice(x.Id!, KeyOf(x.Id!, x.Hw), kind, NameOf(x.Hw.Concat(x.Compat), Str(x.Row, "Name"), kind), x.Hw, x.Compat, x.Code,
                drv is null ? null : Str(drv, "DriverProviderName"), drv is null ? null : Str(drv, "DriverVersion"),
                drv is null ? null : Str(drv, "InfName"), drv is null ? null : Str(drv, "Signer")));
        }
        // The scan part of a multifunction device reports a vendor class (FF): it counts only beside a printer/scanner of the same VID/PID.
        foreach (var x in raw.Where(x => x.Code == 28 && x.Compat.Any(i => i.StartsWith(@"USB\Class_FF", StringComparison.OrdinalIgnoreCase))))
        {
            var vp = VidPidOf(x.Id!, x.Hw);
            var sibling = vp is null ? null : found.FirstOrDefault(f => string.Equals(VidPidOf(f.DeviceId, f.HardwareIds), vp, StringComparison.OrdinalIgnoreCase));
            if (sibling is null || found.Any(f => f.DeviceId.Equals(x.Id, StringComparison.OrdinalIgnoreCase))) continue;
            var name = sibling.Name is UnnamedPrinter or UnnamedScanner ? UnnamedScanner : sibling.Name + " (scan)";
            found.Add(new UsbDevice(x.Id!, vp!, DeviceKind.Scanner, name, x.Hw, x.Compat, x.Code));
        }
        return found;
    }

    static DeviceKind? KindOf(List<string> hw, List<string> compat, string? pnpClass)
    {
        bool Has(string prefix) => hw.Concat(compat).Any(i => i.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        if (Has(@"USB\Class_07") || Has(@"USBPRINT\") || string.Equals(pnpClass, "Printer", StringComparison.OrdinalIgnoreCase)) return DeviceKind.Printer;
        // Some webcams (USB video class 0E) also sit in the PnP class Image.
        if (Has(@"USB\Class_06") || string.Equals(pnpClass, "Image", StringComparison.OrdinalIgnoreCase) && !Has(@"USB\Class_0E")) return DeviceKind.Scanner;
        return null;
    }

    public static string? VidPidOf(string id, IEnumerable<string> hw) =>
        hw.Prepend(id).Select(i => VidPid.Match(i)).FirstOrDefault(m => m.Success)?.Value.ToUpperInvariant();

    static string KeyOf(string id, List<string> hw) =>
        hw.FirstOrDefault(i => i.StartsWith(@"USBPRINT\", StringComparison.OrdinalIgnoreCase)) ?? VidPidOf(id, hw) ?? id;

    static string NameOf(IEnumerable<string> ids, string? wmiName, DeviceKind kind)
    {
        foreach (var i in ids)
            if (Ieee1284.Match(i) is { Success: true } m)
            {
                var (mfg, mdl) = (m.Groups[1].Value.Trim(), m.Groups[2].Value.Trim());
                return mdl.StartsWith(mfg, StringComparison.OrdinalIgnoreCase) ? mdl : $"{mfg} {mdl}";
            }
        if (wmiName != null && !Generic.Any(g => wmiName.Equals(g, StringComparison.OrdinalIgnoreCase))) return wmiName;
        return kind == DeviceKind.Printer ? UnnamedPrinter : UnnamedScanner;
    }

    static string? Str(IReadOnlyDictionary<string, object?> row, string key) =>
        row.TryGetValue(key, out var v) && v?.ToString()?.Trim() is { Length: > 0 } s ? s : null;

    static List<string> Arr(IReadOnlyDictionary<string, object?> row, string key) =>
        row.TryGetValue(key, out var v) && v is IEnumerable<string> a ? a.Where(s => !string.IsNullOrWhiteSpace(s)).ToList() : new();
}
