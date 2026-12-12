using CommunityToolkit.Mvvm.Input;
using Installer.Core.Drivers;
using Installer.Core.Model;

namespace Installer.App.ViewModels;

/// <summary>A connected USB printer/scanner, its state and the one button that helps it ("Cài ngay", "Sửa lỗi", "Kiểm tra" or none).</summary>
public sealed class DeviceRowViewModel
{
    /// <param name="driver">The vault's driver for this device, if any.</param>
    /// <param name="reported">The admin has the devices the vault holds no driver for.</param>
    public DeviceRowViewModel(DeviceState state, PackageEntry? driver, bool reported, DevicesViewModel page)
    {
        State = state;
        // an unnamed device is told apart by its VID/PID
        Title = Name is UsbDevices.UnnamedPrinter or UsbDevices.UnnamedScanner ? $"{Name} {UsbDevices.VidPidOf(state.Device.DeviceId, state.Device.HardwareIds)}".Trim() : Name;
        var faults = state.Problems.Where(p => p.Kind != ProblemKind.NoDriver).ToList();
        var noDriver = faults.Count < state.Problems.Count;
        (StateText, Tone, ActionText, IsPrimary) =
            noDriver && driver != null ? ("Chưa có driver", "warn", "Cài ngay", true)
            : faults.Count > 0 ? ("Có lỗi: " + string.Join("; ", faults.Select(p => p.Short)), "danger", "Sửa lỗi", true)
            : noDriver ? ("Kho chưa có driver" + (reported ? ", đã báo quản trị" : ""), "muted", null, false)
            : state.Complete ? ("Đang dùng tốt", "ok", "Kiểm tra", false)
            : ("Chưa kiểm tra được hết", "muted", "Kiểm tra", false);
        if (noDriver) Driver = driver;
        ActCommand = new AsyncRelayCommand(() => page.ActAsync(this), () => ActionText != null && page.CanAct);
    }

    public DeviceState State { get; }
    /// <summary>The package "Cài ngay" installs; null on every other row.</summary>
    public PackageEntry? Driver { get; }
    public int Stt { get; set; }
    public string Name => State.Device.Name;
    public string Title { get; }
    public string KindText => State.Device.Kind == DeviceKind.Printer ? "Máy in" : "Máy scan";
    public string StateText { get; }
    /// <summary>ok, warn, danger or muted.</summary>
    public string Tone { get; }
    public string? ActionText { get; }
    /// <summary>The device needs this button; the badge counts these.</summary>
    public bool IsPrimary { get; }
    public IAsyncRelayCommand ActCommand { get; }
}
