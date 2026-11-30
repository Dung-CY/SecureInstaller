using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core.Scanning;

namespace Installer.App.ViewModels;

/// <summary>"Sửa thông tin máy chờ duyệt": the six details of one pending machine; Lưu needs at least one identifier.</summary>
public partial class EditPendingViewModel : DialogViewModel
{
    public EditPendingViewModel(PendingMachineRow row)
    {
        var p = MachineIds.Parse(row.Ids);
        _unit = row.Unit; _hostname = row.Hostname ?? ""; _maker = row.Maker ?? "";
        _serial = p.Serial; _mac = p.Mac; _disk = p.Disk;
        SourceText = $"Nguồn: {row.Source} · đang chờ duyệt — sửa xong bấm Lưu, rồi Duyệt để đưa vào Dữ liệu tổng.";
    }

    public string SourceText { get; }
    [ObservableProperty] private string _unit;
    [ObservableProperty] private string _hostname;
    [ObservableProperty] private string _maker;
    [ObservableProperty] private string _serial;
    [ObservableProperty] private string _mac;
    [ObservableProperty] private string _disk;

    /// <summary>The corrected machine after Lưu; null when cancelled.</summary>
    public SystemMachine? Result { get; private set; }

    protected override IEnumerable<ITickRow> Shown => Array.Empty<ITickRow>();

    [RelayCommand]
    private void Save()
    {
        if (string.IsNullOrWhiteSpace(Serial) && string.IsNullOrWhiteSpace(Mac) && string.IsNullOrWhiteSpace(Disk))
        {
            Error = "Cần ít nhất 1 trong 3 thông số: seri máy, MAC, seri ổ cứng.";
            return;
        }
        Error = null;
        static string? Opt(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        Result = new SystemMachine(Opt(Unit), Opt(Hostname), MachineIds.Join(Serial, Mac, Disk), Opt(Maker));
        Close?.Invoke(true);
    }
}
