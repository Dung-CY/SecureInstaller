using System.Diagnostics;
using System.Windows;
using Installer.App.Views;
using Installer.Updater.ViewModels;
using Installer.Updater.Watch;
using Installer.Updater.Winget;

namespace Installer.Updater.Views;

public partial class MainWindow : Window
{
    static readonly HttpClient Http = CreateHttp();

    static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("SecureInstaller-CapNhat/1.0");
        return h;
    }

    readonly MainViewModel _vm;

    public MainWindow()
    {
        InitializeComponent();
        var baseDir = AppContext.BaseDirectory;
        _vm = new MainViewModel(new WatchStore(WatchStore.DefaultPath), Path.Combine(baseDir, "tai-ve"), Http,
            ct => WingetIndex.LoadAsync(Http, Path.Combine(baseDir, "danh-muc-winget"), ct))
        {
            ShowAdd = d => Task.FromResult(Dim.While(() => new DialogWindow(d) { Owner = this, Width = 820, Height = 680, MinWidth = 640 }.ShowDialog() == true)),
            PickFolder = () => Dim.While(() =>
            {
                var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Chọn thư mục để xuất" };
                return dlg.ShowDialog(this) == true ? dlg.FolderName : null;
            }),
            PickFiles = () => Dim.While(() =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Bộ cài (*.exe;*.msi)|*.exe;*.msi", Multiselect = true };
                return dlg.ShowDialog(this) == true ? dlg.FileNames : null;
            }),
            PickDriverList = () => Dim.While(() =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Mở danh sách thiếu driver", Filter = "Danh sách thiếu driver (thieu-driver-*.json)|thieu-driver-*.json|Tệp JSON (*.json)|*.json" };
                return dlg.ShowDialog(this) == true ? dlg.FileName : null;
            }),
            Confirm = msg => Dim.While(() => MessageBox.Show(this, msg, "Xác nhận", MessageBoxButton.YesNo, MessageBoxImage.Question)) == MessageBoxResult.Yes,
            OpenFolder = zip => Process.Start("explorer.exe", $"/select,\"{zip}\""),
        };
        try { _vm.Load(); }
        catch (Exception ex)
        {
            // keep the unreadable list: the next save would otherwise replace it
            try { File.Copy(WatchStore.DefaultPath, WatchStore.DefaultPath + ".loi", true); } catch { }
            _vm.Status = "Lỗi: không đọc được theo-doi.json (bản cũ giữ ở theo-doi.json.loi) — " + ex.Message;
        }
        DataContext = _vm;
    }

    // Dropping .exe/.msi files on the window = "Thêm tệp…"
    void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && _vm.AddFilesCommand.CanExecute(null)) _ = _vm.AddFilesAsync(files);
    }
}
