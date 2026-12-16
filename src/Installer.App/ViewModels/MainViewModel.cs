using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Installer.Core;
using Installer.Core.Model;

namespace Installer.App.ViewModels;

public partial class MainViewModel : ObservableObject
{
    [ObservableProperty] private object? _current;
    /// <summary>The main list of this session; it also drives the side panel (machine card, menu). Null before login.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowShell))] private PackageListViewModel? _home;

    /// <summary>The side panel shows once the session has its main list, and not on the login / setup / Secure Boot screens.</summary>
    public bool ShowShell => Home != null && Current is not (LoginViewModel or CardViewModel or SessionSetupViewModel or SecureBootBlockViewModel);

    /// <summary>Which side-panel item is lit: install, scan, devices, machines, approval, repair, password or admin.</summary>
    public string ActivePage => Current switch
    {
        DashboardViewModel => "dashboard",
        ScanReportViewModel => "scan",
        DevicesViewModel => "devices",
        NoticesViewModel => "notices",
        MachinesViewModel { IsApprovalPage: true } => "approval",
        MachinesViewModel => "machines",
        RepairViewModel => "repair",
        ChangePasswordViewModel => "password",
        AdminViewModel or PackageEditorViewModel => "admin",
        _ => "install",
    };

    partial void OnCurrentChanged(object? oldValue, object? newValue)
    {
        // a screen left while it saves stays watched until it is done
        var back = newValue != null && _leftSaving.Remove(newValue);
        var left = oldValue != null && SavingText(oldValue) != null;
        if (left) _leftSaving.Add(oldValue!);
        Watch(left ? null : oldValue, back ? null : newValue);
        OnPropertyChanged(nameof(ShowShell)); OnPropertyChanged(nameof(ActivePage));
    }
    partial void OnDevicesChanged(DevicesViewModel? oldValue, DevicesViewModel? newValue) => Watch(oldValue, newValue);
    partial void OnBackgroundQueueChanged(QueueInstallViewModel? oldValue, QueueInstallViewModel? newValue) => Watch(oldValue, newValue);

    /// <summary>"Đăng xuất" follows <see cref="CloseBlockedMessage"/>, which depends on the screen or queue shown and on its IsDone / IsBusy.</summary>
    private void Watch(object? old, object? now)
    {
        if (old is INotifyPropertyChanged o) o.PropertyChanged -= OnBusyChanged;
        if (now is INotifyPropertyChanged n) n.PropertyChanged += OnBusyChanged;
        CloseBlockedChanged();
    }

    private void OnBusyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(QueueInstallViewModel.IsDone) or nameof(AdminViewModel.IsBusy))) return;
        if (SavingText(sender) is null && _leftSaving.Remove(sender!)) ((INotifyPropertyChanged)sender!).PropertyChanged -= OnBusyChanged;
        CloseBlockedChanged();
    }

    /// <summary>Screens the user left while they were saving.</summary>
    private readonly List<object> _leftSaving = new();

    /// <summary>The message while a screen saves, else null. Every server call behind IsBusy ends by itself (30 s a call, an upload 60 s
    /// without a byte), so no screen blocks for ever. The first load of Quản trị is busy too but only reads.</summary>
    private static string? SavingText(object? screen) => screen switch
    {
        AdminViewModel { IsBusy: true, IsLoaded: true } or PackageEditorViewModel { IsBusy: true } => "Đang xử lý. Vui lòng đợi trước khi thoát.",
        RepairViewModel { IsBusy: true } => "Đang lưu Sổ sửa chữa. Vui lòng đợi trước khi thoát.",
        MachinesViewModel { IsBusy: true } => "Đang xử lý danh sách máy. Vui lòng đợi trước khi thoát.",
        ChangePasswordViewModel { IsBusy: true } => "Đang đổi mật khẩu. Vui lòng đợi trước khi thoát.",
        _ => null,
    };

    private void CloseBlockedChanged() { OnPropertyChanged(nameof(CloseBlockedMessage)); LogoutCommand.NotifyCanExecuteChanged(); LoginCommand.NotifyCanExecuteChanged(); }

    /// <summary>Set by the app: the sign-in box over a guest's screen.</summary>
    public Action? OpenLogin { get; set; }

    /// <summary>"Đăng nhập" of a guest; blocked like "Đăng xuất", which it includes.</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand(CanExecute = nameof(CanLogout))]
    private void Login() { if (CanLogout()) OpenLogin?.Invoke(); }

    /// <summary>Set by the app: ends the session and shows the login screen.</summary>
    public Action? EndSession { get; set; }

    private bool CanLogout() => CloseBlockedMessage is null;

    /// <summary>"Đăng xuất" in the side panel; blocked as closing the window is (its tooltip says why).</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand(CanExecute = nameof(CanLogout))]
    private void Logout() { if (CanLogout()) EndSession?.Invoke(); }

    /// <summary>"Cài phần mềm" in the side panel.</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void GoHome()
    {
        // from Quản trị, its own Back rebuilds the list from the catalog the admin may have changed
        if (Current is AdminViewModel a && a.BackCommand.CanExecute(null)) { a.BackCommand.Execute(null); return; }
        if (Home != null) NavigateTo(Home);
    }

    /// <summary>"Máy in, máy scan" of this session: kept while the user is elsewhere, so its job goes on; null before login.</summary>
    [ObservableProperty] private DevicesViewModel? _devices;

    /// <summary>"Máy in, máy scan" in the side panel.</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void OpenDevices()
    {
        // from Quản trị, its own Back first takes over the catalog the admin may have changed
        if (Current is AdminViewModel a && a.BackCommand.CanExecute(null)) a.BackCommand.Execute(null);
        if (Devices is not { } d) return;
        NavigateTo(d);
        _ = d.RefreshAsync();
    }

    /// <summary>"Thông báo" of this session (server mode only); null in folder mode and before login.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasNotices))] private NoticesViewModel? _notices;
    /// <summary>Shows the side item (NullToCollapsed only knows strings).</summary>
    public bool HasNotices => Notices != null;

    /// <summary>Set by "SecureInstaller.exe --thong-bao" (the corner box's "Xem chi tiết"): open the page once the list is ready.</summary>
    public bool OpenNoticesAfterLogin { get; set; }

    /// <summary>"Thông báo" in the side panel.</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void OpenNotices()
    {
        if (Current is AdminViewModel a && a.BackCommand.CanExecute(null)) a.BackCommand.Execute(null);
        if (Notices is not { } n) return;
        NavigateTo(n);
        _ = n.LoadAsync();
    }

    /// <summary>An install/uninstall queue running behind the corner card (the user minimised it); null when none.</summary>
    [ObservableProperty] private QueueInstallViewModel? _backgroundQueue;

    /// <summary>"Mở lại" / "Xem kết quả" on the corner card: the queue screen again.</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void OpenQueue()
    {
        if (BackgroundQueue is not { } q) return;
        BackgroundQueue = null;
        q.IsMinimized = false;
        Current = q;
    }

    /// <summary>"Đóng" on the finished card: closes the queue (refreshes the list) without leaving the current screen.</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void CloseQueue()
    {
        if (BackgroundQueue is not { IsDone: true } q) return;
        BackgroundQueue = null;
        if (q.BackCommand.CanExecute(null)) q.BackCommand.Execute(null);
    }

    [ObservableProperty] private string? _vaultInfo;
    [ObservableProperty] private string? _readOnlyNotice;

    public void SetVault(Catalog catalog, bool readOnly)
    {
        VaultInfo = string.Format(System.Globalization.CultureInfo.InvariantCulture, Strings.VaultInfo, catalog.Version, catalog.UpdatedAt.ToLocalTime());
        ReadOnlyNotice = readOnly ? Strings.ReadOnlyNotice : null;
    }

    /// <summary>Environment.TickCount64 when "Chuẩn bị thông tin máy" began; null while it does not run. Closing now could leave BitLocker
    /// with its protectors off and the decryption not started.</summary>
    internal long? PreparingSince { get; set; }
    /// <summary>A step that hangs longer than this no longer keeps the window open.</summary>
    internal TimeSpan PrepareLimit { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>Message to show when the user tries to close the window mid-operation; null when closing is safe.</summary>
    public string? CloseBlockedMessage => PreparingSince is { } t && Environment.TickCount64 - t < PrepareLimit.TotalMilliseconds ? Strings.PreparingMachine : Devices?.BusyMessage ?? (BackgroundQueue is { IsDone: false } ? BackgroundQueue : Current) switch
    {
        QueueInstallViewModel { IsDone: false, IsUninstall: true } => "Đang gỡ cài đặt. Vui lòng đợi hoặc bấm Hủy trước khi thoát.",
        QueueInstallViewModel { IsDone: false } => "Đang cài đặt. Vui lòng đợi hoặc bấm Hủy trước khi thoát.",
        _ => _leftSaving.Prepend(Current).Select(SavingText).FirstOrDefault(t => t != null)
    };

    /// <summary>Leaving a running queue's screen by any route keeps it running behind the corner card; leaving a finished one closes it,
    /// else its list stays locked.</summary>
    public void NavigateTo(object vm)
    {
        if (Current is QueueInstallViewModel { IsDone: false, CanMinimizeQueue: true } q && !ReferenceEquals(vm, q) && !ReferenceEquals(BackgroundQueue, q))
        {
            BackgroundQueue = q;
            q.IsMinimized = true;
        }
        else if (!ReferenceEquals(vm, Current)) CloseFinishedQueue();
        Current = vm;
    }

    /// <summary>Unlocks and refreshes the list behind a finished queue on screen, without going anywhere.</summary>
    internal void CloseFinishedQueue()
    {
        if (Current is not QueueInstallViewModel { IsDone: true } done || Home?.IsInstalling != true) return;
        done.IsMinimized = true;   // its "Quay lại" then does not navigate
        done.BackCommand.Execute(null);
    }
}
