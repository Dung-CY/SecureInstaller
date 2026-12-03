using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core.Errors;
using Installer.Core.Server;

namespace Installer.App.ViewModels;

/// <summary>Tab Máy chủ (server mode only): the SecureInstaller build the clients update to, and the server addresses they use.</summary>
public partial class AdminViewModel
{
    public const string AddressesEmpty = "Cần ít nhất một địa chỉ máy chủ";
    public const string AddressBad = "Địa chỉ “{0}” không hợp lệ: chỉ ghi tên máy hoặc địa chỉ IPv4, không kèm https:// hay cổng";
    public const string AddressTwice = "Có địa chỉ bị trùng, mỗi địa chỉ chỉ ghi một dòng";
    public const string PortBad = "Cổng phải là số từ 1 đến 65535";
    public const string AddressMissing = "Danh sách không có địa chỉ máy này đang dùng ({0}, cổng {1}). Nếu các địa chỉ mới không kết nối được, máy trạm sẽ mất kết nối với máy chủ. Vẫn lưu danh sách này?";

    /// <summary>False until both cards have their data: nothing can be picked, published or saved before that.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PickReleaseCommand), nameof(PublishReleaseCommand), nameof(SaveAddressesCommand))]
    private bool _isServerTabLoaded;
    /// <summary>Why the tab stayed read-only; the other tabs are not touched by it.</summary>
    [ObservableProperty] private string? _serverTabError;

    private ServerConfig? _serverConfig;

    private async Task LoadServerTabAsync()
    {
        try
        {
            (Release, _serverConfig) = await Task.Run(() => (_backend.ReadAppRelease(), _backend.ReadServerConfig()));
            AddressesText = string.Join(Environment.NewLine, _serverConfig.Addresses);
            PortText = _serverConfig.Port.ToString(CultureInfo.InvariantCulture);
            IsServerTabLoaded = true;
        }
        catch (Exception ex) { ServerTabError = string.Format(LoadFailed, ErrorText.ForUser(ex)); }
    }

    private bool CanChangeServer() => CanMutate() && IsServerTabLoaded;

    // ---------- Bản SecureInstaller ----------

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ReleaseText), nameof(ReleaseAtText))]
    private AppRelease? _release;
    public string ReleaseText => Release is { } r ? "Đang có trên máy chủ: " + r.Version : "Chưa có bản nào trên máy chủ";
    public string ReleaseAtText => Release is { } r ? "đưa lên " + r.At.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) : "";

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(PublishReleaseCommand))]
    private string? _releaseZip;
    [ObservableProperty] private string _releaseVersion = "";
    /// <summary>The busy line during an upload.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(BusyMessage))]
    private string? _uploadText;

    [RelayCommand(CanExecute = nameof(CanChangeServer))]
    private async Task PickRelease()
    {
        if (_pickFile?.Invoke() is not { Length: > 0 } file) return;
        (ReleaseZip, ReleaseVersion) = (null, "");
        var version = "";
        if (await Run(() => version = _backend.ReadReleaseVersion(file))) (ReleaseZip, ReleaseVersion) = (file, version);
    }

    private bool CanPublishRelease() => CanChangeServer() && ReleaseZip is not null;

    [RelayCommand(CanExecute = nameof(CanPublishRelease))]
    private async Task PublishRelease()
    {
        var (zip, version) = (ReleaseZip!, ReleaseVersion.Trim());
        var progress = new Progress<long>(sent => UploadText = $"Đang đưa lên máy chủ: đã gửi {sent >> 20} MB");
        AppRelease? published = null;
        var ok = await Run(() => published = _backend.PublishAppRelease(zip, version, progress), $"Đã đưa bản {version} lên máy chủ");
        UploadText = null;
        if (!ok) return;
        Release = published;
        (ReleaseZip, ReleaseVersion) = (null, "");
    }

    // ---------- Địa chỉ máy chủ ----------

    [ObservableProperty] private string _addressesText = "";
    [ObservableProperty] private string _portText = "";

    [RelayCommand(CanExecute = nameof(CanChangeServer))]
    private async Task SaveAddresses()
    {
        Error = null; Status = null;
        var addresses = AddressesText.Split('\n').Select(a => a.Trim()).Where(a => a.Length > 0).ToList();
        if (!int.TryParse(PortText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port)) port = 0;
        string? Problem(List<string> a) => new ServerList(_serverConfig! with { Addresses = a, Port = port }, 1).Problem();
        if (addresses.Count == 0) { Error = AddressesEmpty; return; }
        switch (Problem(addresses))
        {
            case "addresses":
                Error = addresses.FirstOrDefault(a => Problem(new() { a }) == "addresses") is { } bad ? string.Format(AddressBad, bad) : AddressTwice;
                return;
            case "port": Error = PortBad; return;
        }
        if (_backend.ServerAddress is { } now && !(port == now.Port && addresses.Contains(now.Host, StringComparer.OrdinalIgnoreCase))
            && !_confirm(string.Format(AddressMissing, now.Host, now.Port))) return;
        if (await Run(() => _backend.SaveServerConfig(addresses, port), "Đã lưu danh sách địa chỉ máy chủ"))
            AddressesText = string.Join(Environment.NewLine, addresses);
    }
}
