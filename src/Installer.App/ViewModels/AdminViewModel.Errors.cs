using Installer.Core.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core.Errors;

namespace Installer.App.ViewModels;

/// <summary>One fault of "Lỗi", whichever PCs had it.</summary>
public sealed partial class ErrorRowViewModel(ErrorRow row) : ObservableObject, ITickRow
{
    public ErrorRow Row => row;
    public string VersionsText => Or(row.Versions);
    /// <summary>"Win 10, 11": which Windows, the full names in the tooltip.</summary>
    public string WindowsText => row.Windows.Count == 0 ? "—" : "Win " + string.Join(", ", row.Windows.Select(w => w.Split(' ') is [_, var n, ..] ? n : w).Distinct());
    public string? WindowsTip => row.Windows.Count == 0 ? null : string.Join(Environment.NewLine, row.Windows);
    public string LastText => row.Last.ToLocalTime().ToString("dd/MM/yyyy");
    public string Tone => row.State switch { ErrorRow.Fixed => "ok", ErrorRow.Again => "warn", _ => "danger" };
    static string Or(IReadOnlyList<string> v) => v.Count == 0 ? "—" : string.Join(", ", v);
    [ObservableProperty] private int _stt;
    [ObservableProperty] private bool _isChecked;
}

/// <summary>Quản trị › "Lỗi": the faults of every PC grouped by cause, from the entries the Nhật ký tab loaded. Nothing here names a PC; the
/// log does. "Đóng gói gửi hỗ trợ…" saves the ticked ones to a zip.</summary>
public partial class AdminViewModel
{
    public const int ErrorsTabIndex = 10;

    static readonly string[] TabNames = { "Phần mềm", "Bộ cài đặt", "Người dùng", "Đơn vị", "Cấu hình quét", "Nhật ký", "Lịch sử quét", "Máy chủ", "Driver", "Thiết bị cần xử lý", "Lỗi" };
    internal string TabName => TabNames.ElementAtOrDefault(SelectedTabIndex) ?? "";

    private TickSet<ErrorRowViewModel>? _errorTicks;
    public TickSet<ErrorRowViewModel> ErrorTicks => _errorTicks ??= new(() =>
    {
        MarkErrorsFixedCommand.NotifyCanExecuteChanged(); PackErrorsCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(PackErrorsLabel)); OnPropertyChanged(nameof(ErrorPickTip));
    });
    private List<ErrorRowViewModel>? _allErrors;
    /// <summary>The header counts what is still to be done, whatever the filters show.</summary>
    public int ErrorsCount => _allErrors?.Count(r => r.Row.State != ErrorRow.Fixed) ?? 0;
    public string ErrorsTitle => _allErrors is null ? "Lỗi" : $"Lỗi ({ErrorsCount})";
    public string? ErrorsEmptyText => _allErrors is null || ErrorTicks.Rows.Count > 0 ? null
        : _allErrors.Count == 0 ? "Không có lỗi nào trong 90 ngày gần nhất." : "Không có lỗi nào khớp bộ lọc.";
    public string PackErrorsLabel => ErrorTicks.TickedCount > 0 ? $"Đóng gói gửi hỗ trợ… ({ErrorTicks.TickedCount})" : "Đóng gói gửi hỗ trợ…";
    public string? ErrorPickTip => ErrorTicks.TickedCount == 0 ? "Tích ít nhất một lỗi." : null;

    public const string AllCategories = "Tất cả loại";
    public string[] ErrorCategories { get; } = { AllCategories, ErrorReports.ProgramCategory, ErrorReports.UpdateCategory, ErrorReports.InstallCategory, ErrorReports.UninstallCategory, ErrorReports.DeviceCategory };
    public string[] ErrorStates { get; } = { AllStates, ErrorRow.New, ErrorRow.Again, ErrorRow.Fixed };
    [ObservableProperty] private string _errorCategoryFilter = AllCategories;
    [ObservableProperty] private string _errorStateFilter = AllStates;
    [ObservableProperty] private string _errorSearch = "";
    partial void OnErrorCategoryFilterChanged(string value) => FilterErrors();
    partial void OnErrorStateFilterChanged(string value) => FilterErrors();
    partial void OnErrorSearchChanged(string value) => FilterErrors();

    /// <summary>The last grouping (tests await it).</summary>
    internal Task ErrorsLoad { get; private set; } = Task.CompletedTask;

    private void RefreshErrors() => ErrorsLoad = GroupErrorsAsync(_allLogs);

    private async Task GroupErrorsAsync(List<Installer.Core.Logging.LogEntry> log)
    {
        try
        {
            var (catalog, from) = (_backend.Catalog, _backend.IsServer ? _backend.Username : null);
            var rows = await Task.Run(() =>
            {
                List<string>? server = null;
                if (_backend.IsServer) try { server = _backend.ReadServerConfig().Addresses; } catch (Exception) { }
                return ErrorReports.Group(log, catalog, Clock.Now, from, server);
            });
            if (!ReferenceEquals(log, _allLogs)) return;   // loaded again meanwhile
            var ticked = (_allErrors ?? new()).Where(r => r.IsChecked).Select(r => r.Row.Key).ToHashSet();
            _allErrors = rows.Select(r => new ErrorRowViewModel(r) { IsChecked = ticked.Contains(r.Key) }).ToList();
            OnPropertyChanged(nameof(ErrorsTitle)); OnPropertyChanged(nameof(Groups));
            FilterErrors();
        }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); }
    }

    private void FilterErrors()
    {
        var q = ErrorSearch?.Trim() ?? "";
        ErrorTicks.Show((_allErrors ?? new()).Where(r => (ErrorCategoryFilter == AllCategories || r.Row.Category == ErrorCategoryFilter)
            && (ErrorStateFilter == AllStates || r.Row.State == ErrorStateFilter)
            && (MachinesViewModel.Has(r.Row.Title, q) || MachinesViewModel.Has(r.Row.Sub, q))));
        OnPropertyChanged(nameof(ErrorsEmptyText));
    }

    private List<ErrorRow> TickedErrors => ErrorTicks.Ticked.Select(r => r.Row).ToList();
    private bool CanUseErrors() => !IsBusy && ErrorTicks.TickedCount > 0;

    [RelayCommand(CanExecute = nameof(CanUseErrors))]
    private void PackErrors()
    {
        var vm = new SupportPackViewModel(TickedErrors, () => _pickSaveAs($"loi-gui-ho-tro-{Clock.Now:yyyyMMdd-HHmm}.zip"));
        if (ShowDialog?.Invoke(vm) == true) { Error = null; Status = $"Đã lưu {vm.SavedPath}"; }
    }

    [RelayCommand(CanExecute = nameof(CanUseErrors))]
    private async Task MarkErrorsFixed()
    {
        var rows = TickedErrors;
        string? server = null;
        if (_backend.IsServer) await Run(() => server = _backend.ReadAppRelease()?.Version);   // only offers a choice: without it the others stay
        var vm = new MarkFixedViewModel(rows, server, ErrorReports.AppVersion);
        if (ShowDialog?.Invoke(vm) != true) return;
        var mark = ErrorReports.FixedLog(rows, vm.Version, _backend.Username, Environment.MachineName, Clock.Now);
        if (!await Run(() => _backend.WriteLog(mark))) { Error = $"Chưa đánh dấu được: {Error}"; return; }
        Status = $"Đã đánh dấu {rows.Count} lỗi";
        foreach (var r in _allErrors ?? new()) r.IsChecked = false;
        _allLogs = _allLogs.Append(mark).ToList();
        RefreshErrors();
        await ErrorsLoad;
    }
}
