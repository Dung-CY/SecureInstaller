using CommunityToolkit.Mvvm.ComponentModel;
using Installer.Core;
using Installer.Core.Model;

namespace Installer.App.ViewModels;

public partial class MainViewModel : ObservableObject
{
    [ObservableProperty] private object? _current;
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

    /// <summary>Message to show when the user tries to close the window mid-operation; null when closing is safe.</summary>
    public string? CloseBlockedMessage => (BackgroundQueue is { IsDone: false } ? BackgroundQueue : Current) switch
    {
        QueueInstallViewModel { IsDone: false, IsUninstall: true } => "Đang gỡ cài đặt. Vui lòng đợi hoặc bấm Hủy trước khi thoát.",
        QueueInstallViewModel { IsDone: false } => "Đang cài đặt. Vui lòng đợi hoặc bấm Hủy trước khi thoát.",
        AdminViewModel { IsBusy: true } or PackageEditorViewModel { IsBusy: true } => "Đang xử lý. Vui lòng đợi trước khi thoát.",
        _ => null
    };

    public void NavigateTo(object vm) => Current = vm;
}
