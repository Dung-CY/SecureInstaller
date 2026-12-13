using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core;
using Installer.Core.Drivers;
using Installer.Core.Errors;
using Installer.Core.Install;
using Installer.Core.Model;

namespace Installer.App.ViewModels;

/// <summary>"Máy in, máy scan": the connected devices and what helps them, the vault's drivers and the guide. One per session, so a repair or a
/// download goes on (and its result shows) whatever screen the user is on; the main screen's device group shows <see cref="Attention"/>.
/// The app sets the delegates again whenever it rebuilds the main list.</summary>
public sealed partial class DevicesViewModel : ObservableObject
{
    public DevicesViewModel() => Drivers = new(TicksChanged);

    /// <summary>Slow (WMI), runs off the UI thread; gives null when Windows does not answer. Itself null for a server admin: the drivers only.</summary>
    public Func<List<DeviceState>?>? Read { get; set; }
    /// <summary>After every read; true = the admin has every device the vault holds no driver for.</summary>
    public Func<IReadOnlyList<DeviceState>, Task<bool>>? Report { get; set; }
    /// <summary>The question about stuck jobs comes from a pool thread.</summary>
    public Func<DeviceState, Func<int, Task<bool>>, IProgress<InstallProgress>, CancellationToken, Task<RepairResult>>? Repair { get; set; }
    /// <summary>What a repair could not fix, for the admin: null = nothing (new) to send, true = the admin has it, false = it waits on this PC.</summary>
    public Func<DeviceState, RepairResult, Task<bool?>>? Send { get; set; }
    /// <summary>A test page on this print queue; slow, throws.</summary>
    public Action<string>? Print { get; set; }
    /// <summary>"Cài ngay": the install queue.</summary>
    public Action<PackageEntry>? Install { get; set; }
    /// <summary>Package ids, target folder, with the scan software; null = the session was lost and the login screen already says so.</summary>
    public Func<IReadOnlyList<string>, string, bool, IProgress<InstallProgress>, CancellationToken, Task<List<DriverExportResult>?>>? Export { get; set; }
    public Func<string?>? PickFolder { get; set; }
    public Func<string, string?>? PickSaveAs { get; set; }
    /// <summary>Deletes print jobs: its default answer is No.</summary>
    public Func<string, bool>? Confirm { get; set; }
    public Func<object, bool>? ShowDialog { get; set; }
    public Action<string>? OpenFolder { get; set; }
    /// <summary>An install queue is open.</summary>
    public Func<bool> Locked { get; set; } = () => false;
    /// <summary>The main list locks its installs while a repair or a download runs.</summary>
    public Action? BusyChanged { get; set; }
    internal TimeSpan ReadLimit { get; set; } = TimeSpan.FromSeconds(60);

    private Catalog _catalog = Catalog.Empty();
    private bool _ended;

    /// <summary>The vault's drivers; ticks are kept.</summary>
    public void Use(Catalog catalog)
    {
        _catalog = catalog;
        var ticked = _all.Where(d => d.IsChecked).Select(d => d.PackageId).ToHashSet();
        _all = (catalog.Drivers ?? new()).Select(d => (Driver: d, Package: PackageOf(d)))
            .Where(x => x.Package != null).Select(x => new DriverRowViewModel(x.Driver, x.Package!, DriverIds.Scans(x.Driver) && x.Driver.ScanAppId is { } app ? DriverIds.Newest(catalog, app) : null) { IsChecked = ticked.Contains(x.Driver.PackageId) })
            .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        ShowDrivers();
        if (_read) ShowStates();
        OnPropertyChanged(nameof(ShowDevices));
        LockChanged();
    }

    private PackageEntry? PackageOf(DriverInfo d) => _catalog.Packages.FirstOrDefault(p => p.Id == d.PackageId);

    /// <summary>The session is over: stops what runs, closes its result box, and nothing arriving later does anything.</summary>
    public void End()
    {
        _ended = true;
        _cts?.Cancel();
        _box?.Close?.Invoke(false);
    }

    // ---------- connected devices ----------

    public bool ShowDevices => Read != null;
    public ObservableCollection<DeviceRowViewModel> Devices { get; } = new();
    /// <summary>The rows with something to do or to know, for the main screen: the first rows of <see cref="Devices"/>.</summary>
    public ObservableCollection<DeviceRowViewModel> Attention { get; } = new();
    public bool HasAttention => Attention.Count > 0;
    /// <summary>Devices a button helps, on the side-panel item; null = none.</summary>
    public string? Badge => Devices.Count(d => d.IsPrimary) is > 0 and var n ? n.ToString() : null;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(DevicesNote)), NotifyCanExecuteChangedFor(nameof(RescanCommand))] private bool _isReading;
    private List<DeviceState> _states = new();
    private bool _read, _readFailed, _reported;
    private int _readNo;
    private Task _reading = Task.CompletedTask;

    public string? DevicesNote =>
        _readFailed ? "Chưa đọc được thiết bị đang kết nối. " + (Devices.Count > 0 ? "Danh sách dưới đây là của lần đọc trước. " : "") + "Hãy bấm Quét lại thiết bị."
        : _read ? Devices.Count == 0 ? "Không thấy máy in, máy scan nào cắm cổng USB. Hãy cắm cáp, bật nguồn thiết bị rồi bấm Quét lại thiết bị." : null
        : IsReading ? "Đang đọc thiết bị…" : null;

    /// <param name="fresh">Read again even when a read is running: something just changed.</param>
    public Task RefreshAsync(bool fresh = false)
    {
        if (_ended || IsBusy || Read is not { } read) return Task.CompletedTask;
        return !fresh && IsReading ? _reading : _reading = ReadAsync(read, ++_readNo);
    }

    private async Task ReadAsync(Func<List<DeviceState>?> read, int no)
    {
        IsReading = true;
        List<DeviceState>? found = null;
        // shortcut: a WMI call that hangs keeps its thread until Windows answers; only the waiting ends here
        try { found = await Task.Run(read).WaitAsync(ReadLimit); } catch (Exception) { }
        if (_ended || no != _readNo) return;
        _readFailed = found is null;
        if (found != null) { (_states, _read, _reported) = (found, true, false); ShowStates(); }
        IsReading = false;
        OnPropertyChanged(nameof(DevicesNote));
        if (found is null || Report is not { } report) return;
        var reported = false;
        try { reported = await report(found); } catch (Exception) { }
        if (_ended || no != _readNo || !reported) return;
        _reported = true;
        ShowStates();
    }

    private void ShowStates()
    {
        var rows = _states.Select(s => new DeviceRowViewModel(s, DriverMatcher.Best(s.Device, _catalog.Drivers) is { } d ? PackageOf(d) : null, _reported, this))
            .OrderBy(r => r.IsPrimary ? 0 : r.ActionText is null ? 1 : 2).ToList();
        Devices.Clear(); Attention.Clear();
        foreach (var r in rows)
        {
            r.Stt = Devices.Count + 1;
            Devices.Add(r);
            if (r.IsPrimary || r.ActionText is null) Attention.Add(r);
        }
        OnPropertyChanged(nameof(HasAttention));
        OnPropertyChanged(nameof(Badge));
    }

    private bool CanRescan() => ShowDevices && !IsReading && !IsBusy && !_ended;
    [RelayCommand(CanExecute = nameof(CanRescan))]
    private Task Rescan() { Say(null); return RefreshAsync(true); }

    internal const string QueueReason = "Đang cài hoặc gỡ phần mềm. Hãy đợi xong rồi đóng hàng đợi.";
    public const string JobReason = "Đang sửa lỗi hoặc tải driver. Hãy đợi xong hoặc bấm Hủy.";
    /// <summary>Why the buttons are grey (tooltip); null when nothing runs.</summary>
    public string? LockReason => IsBusy ? JobReason : Locked() ? QueueReason : null;

    /// <summary>The install queue opened or closed, or a job began or ended.</summary>
    public void LockChanged()
    {
        foreach (var d in Devices) d.ActCommand.NotifyCanExecuteChanged();
        RescanCommand.NotifyCanExecuteChanged();
        DownloadCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(LockReason));
    }

    internal bool CanAct => !IsBusy && !_ended && !Locked();

    internal async Task ActAsync(DeviceRowViewModel row)
    {
        if (!CanAct) return;
        if (row.Driver != null) { Install?.Invoke(row.Driver); return; }
        if (Repair is not { } repair) return;
        for (var state = row.State; ;)
        {
            var result = await RunAsync((row.IsPrimary ? "Đang sửa lỗi: " : "Đang kiểm tra: ") + row.Name, "Đang sửa lỗi máy in, máy scan. Vui lòng đợi hoặc bấm Hủy trước khi thoát.", async (progress, ct) =>
            {
                var ui = SynchronizationContext.Current;
                var r = await repair(state, n => AskAsync(ui, n, row.Name, ct), progress, ct);
                if (_ended || r.Cancelled) return (r, (bool?)null);
                _cts = null; CancelJobCommand.NotifyCanExecuteChanged();   // Windows is done: nothing left to stop
                // Paper, disk and cable are the user's: the admin hears nothing of them.
                if (r.Fixed || r.Advice && r.After?.Healthy == true || Send is not { } send) return (r, null);
                JobStep = "Đang ghi lỗi cho quản trị…";
                try { return (r, await send(state, r)); } catch (Exception) { return (r, null); }
            });
            if (_ended) return;
            _ = RefreshAsync(true);
            if (result.r is null) return;   // told in the status line
            if (result.r.Cancelled) { Say(Strings.RepairCancelled); return; }
            if (!Show(RepairResultViewModel.ForRepair(state, result.r, result.Item2, Print)) || !CanAct) return;
            state = result.r.After ?? state;
        }
    }

    private Task<bool> AskAsync(SynchronizationContext? ui, int jobs, string name, CancellationToken ct)
    {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Ask()
        {
            var yes = false;
            try
            {
                yes = !_ended && !ct.IsCancellationRequested && Confirm?.Invoke(
                    $"Xóa {jobs} lệnh in bị kẹt của {name}?\n\nCác tài liệu này sẽ mất, muốn in phải gửi lại từ đầu.") == true && !_ended;
            }
            catch (Exception) { }
            answer.SetResult(yes);
        }
        if (ui is null) Ask(); else ui.Post(_ => Ask(), null);
        return answer.Task;
    }

    private DialogViewModel? _box;
    private bool Show(DialogViewModel box)
    {
        _box = box;
        try { return ShowDialog?.Invoke(box) == true && !_ended; }
        finally { _box = null; }
    }

    // ---------- the one job that may run: a repair or a download ----------

    [ObservableProperty, NotifyPropertyChangedFor(nameof(BusyMessage)), NotifyCanExecuteChangedFor(nameof(CancelJobCommand))] private bool _isBusy;
    /// <summary>Why the window cannot close and "Đăng xuất" waits; null when nothing runs.</summary>
    public string? BusyMessage => IsBusy ? _busyMessage : null;
    private string? _busyMessage;
    [ObservableProperty] private string _jobTitle = "";
    [ObservableProperty] private string _jobStep = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsJobIndeterminate))] private int? _jobPercent;
    public bool IsJobIndeterminate => JobPercent is null;
    private CancellationTokenSource? _cts;
    private string _realStep = "";

    [ObservableProperty] private string? _status;
    [ObservableProperty] private string? _statusError;
    private void Say(string? status, string? error = null) => (Status, StatusError) = (status, error);

    private async Task<T?> RunAsync<T>(string title, string busyMessage, Func<IProgress<InstallProgress>, CancellationToken, Task<T>> job)
    {
        using var cts = _cts = new CancellationTokenSource();
        Say(null);
        (JobTitle, JobStep, JobPercent, _busyMessage) = (title, _realStep = "Đang chuẩn bị…", null, busyMessage);
        SetBusy(true);
        var progress = new Progress<InstallProgress>(p =>
        {
            if (_ended || !ReferenceEquals(_cts, cts) || cts.IsCancellationRequested) return;   // a late report of an earlier job
            (JobStep, JobPercent) = (_realStep = p.Step, p.Percent);
        });
        try { return await job(progress, cts.Token); }
        catch (Exception ex) { Say(null, ErrorText.ForUser(ex)); return default; }
        finally { _cts = null; SetBusy(false); }
    }

    private void SetBusy(bool busy) { IsBusy = busy; LockChanged(); BusyChanged?.Invoke(); }

    /// <summary>A download waits for the network (any thread).</summary>
    public void SetWaiting(bool waiting) { if (IsBusy && _cts is { IsCancellationRequested: false }) JobStep = waiting ? Strings.WaitingForNetwork : _realStep; }

    private bool CanCancelJob() => IsBusy && _cts is { IsCancellationRequested: false };
    [RelayCommand(CanExecute = nameof(CanCancelJob))]
    private void CancelJob()
    {
        _cts?.Cancel();
        JobStep = "Đang dừng…";
        CancelJobCommand.NotifyCanExecuteChanged();
    }

    // ---------- drivers of the vault ----------

    private List<DriverRowViewModel> _all = new();
    /// <summary>The rows shown; "select all" ticks these, a download takes every ticked row, shown or not.</summary>
    public TickSet<DriverRowViewModel> Drivers { get; }
    /// <summary>all, printer or scanner.</summary>
    [ObservableProperty] private string _filter = "all";
    [ObservableProperty] private string _search = "";
    partial void OnFilterChanged(string value) => ShowDrivers();
    partial void OnSearchChanged(string value) => ShowDrivers();
    [RelayCommand] private void SetFilter(string filter) => Filter = filter;

    public string AllLabel => $"Tất cả ({_all.Count})";
    public string PrinterLabel => $"Máy in ({_all.Count(d => d.Prints)})";
    public string ScannerLabel => $"Máy scan ({_all.Count(d => d.Scans)})";
    public string? DriversNote => _all.Count == 0 ? "Kho chưa có driver máy in, máy scan nào."
        : Drivers.Rows.Count == 0 ? "Không có driver nào khớp với bộ lọc và từ tìm." : null;

    private void ShowDrivers()
    {
        var q = Search.Trim();
        Drivers.Show(_all.Where(d => (Filter == "all" || (Filter == "printer" ? d.Prints : d.Scans)) && (q.Length == 0 || d.Matches(q))));
        foreach (var n in new[] { nameof(AllLabel), nameof(PrinterLabel), nameof(ScannerLabel), nameof(DriversNote) }) OnPropertyChanged(n);
    }

    private int Ticked => _all.Count(d => d.IsChecked);
    public string DownloadLabel => Ticked is > 0 and var n ? $"Tải về… ({n})" : "Tải về…";
    /// <summary>The linked scan software goes into the folder of each scanner driver.</summary>
    [ObservableProperty] private bool _withScanApp = true;
    public bool CanAddScanApp => _all.Any(d => d.IsChecked && d.ScanApp != null);
    public string ScanAppLabel => "Kèm phần mềm scan" + (CanAddScanApp ? $" ({string.Join(", ", _all.Where(d => d.IsChecked && d.ScanApp != null).Select(d => d.ScanApp!.Name).Distinct())})" : "");
    private void TicksChanged()
    {
        foreach (var n in new[] { nameof(DownloadLabel), nameof(CanAddScanApp), nameof(ScanAppLabel) }) OnPropertyChanged(n);
        DownloadCommand.NotifyCanExecuteChanged();
    }

    private bool CanDownload() => CanAct && Ticked > 0;
    [RelayCommand(CanExecute = nameof(CanDownload))]
    private async Task Download()
    {
        if (Export is not { } export || PickFolder?.Invoke() is not { } folder || !CanDownload()) return;   // a queue may have opened meanwhile
        var ids = _all.Where(d => d.IsChecked).Select(d => d.PackageId).ToList();
        var withApp = WithScanApp && CanAddScanApp;
        var results = await RunAsync("Đang tải driver về", "Đang tải driver. Vui lòng đợi hoặc bấm Hủy trước khi thoát.", (progress, ct) => export(ids, folder, withApp, progress, ct));
        if (_ended || results is null) return;
        if (results.All(r => r.State == DriverExportState.Cancelled)) Say("Đã dừng tải driver.");
        else Show(RepairResultViewModel.ForExport(results, OpenFolder));
    }

    // ---------- guide ----------

    [RelayCommand]
    private async Task SaveGuide()
    {
        if (PickSaveAs?.Invoke(DriverGuide.FileName) is not { } path) return;
        try { await Task.Run(() => DriverGuide.Save(path)); Say("Đã lưu hướng dẫn: " + path); }
        catch (Exception ex) { Say(null, "Không lưu được hướng dẫn: " + ErrorText.ForUser(ex)); }
    }
}

/// <summary>One driver of the vault on "Máy in, máy scan".</summary>
public sealed partial class DriverRowViewModel(DriverInfo driver, PackageEntry package, PackageEntry? scanApp = null) : ObservableObject, ITickRow
{
    [ObservableProperty] private int _stt;
    [ObservableProperty] private bool _isChecked;
    public string PackageId => driver.PackageId;
    public PackageEntry? ScanApp => scanApp;
    public string Name => driver.Name;
    // a driver stored before Multi existed tells its printer part by its USBPRINT ids
    public bool Prints => driver.Class == "Printer" || driver.Multi || driver.HardwareIds.Any(i => i.StartsWith(@"USBPRINT\", StringComparison.OrdinalIgnoreCase));
    public bool Scans => DriverIds.Scans(driver);
    public string KindText => !Scans ? "Máy in" : Prints ? "Máy in, scan" : "Máy scan";
    public string Provider => driver.Provider ?? "—";
    public string Version => InfFile.SplitDriverVer(driver.DriverVer).Version?.ToString() ?? "—";
    public string SizeText => string.Format(Vi, "{0:0.0} MB", Math.Max(0.1, package.BlobSize / (double)(1 << 20)));
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");
    internal bool Matches(string q) => driver.Models.Append(Name).Append(Provider).Any(s => MachinesViewModel.Has(s, q));
}
