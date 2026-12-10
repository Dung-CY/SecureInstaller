using CommunityToolkit.Mvvm.Input;
using Installer.Core.Drivers;
using Installer.Core.Model;

namespace Installer.App.ViewModels;

/// <summary>A USB printer/scanner without a driver on the main screen: "Cài ngay" when the vault has one, else "đã báo quản trị".</summary>
public sealed class DeviceRowViewModel
{
    public DeviceRowViewModel(int stt, UsbDevice device, PackageEntry? driver, Func<bool> idle, Action<PackageEntry> install)
    {
        Stt = stt;
        Name = device.Name;
        // an unnamed device is told apart by its VID/PID
        VidPid = device.Name is UsbDevices.UnnamedPrinter or UsbDevices.UnnamedScanner ? UsbDevices.VidPidOf(device.DeviceId, device.HardwareIds) : null;
        KindText = device.Kind == DeviceKind.Printer ? "Máy in" : "Máy scan";
        CanInstall = driver != null;
        Note = CanInstall ? null : "đã báo quản trị";
        InstallCommand = new RelayCommand(() => install(driver!), () => CanInstall && idle());
    }

    public int Stt { get; }
    public string Name { get; }
    public string? VidPid { get; }
    public string Text => $"{Name} chưa có driver";
    public string KindText { get; }
    public bool CanInstall { get; }
    public string? Note { get; }
    public IRelayCommand InstallCommand { get; }
}
