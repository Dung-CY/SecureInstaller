using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.App.ViewModels;
using Installer.Core;
using Installer.Core.Drivers;
using Installer.Core.Model;
using Installer.Core.Platform;
using Installer.Core.Updates;
using Installer.Updater.Drivers;
using Installer.Updater.Watch;
using Installer.Updater.Winget;

namespace Installer.Updater.ViewModels;

public enum RowState { None, New, Downloading, NotExported, Unverified, Exported, Error }

/// <summary>One watched program in the list.</summary>
public sealed partial class WatchRow(WatchItem item) : ObservableObject, ITickRow
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Downloaded), nameof(State), nameof(StateText), nameof(SourceText), nameof(Tip))]
    private WatchItem _item = item;
    [ObservableProperty] private bool _isChecked;
    [ObservableProperty] private int _stt;
    [ObservableProperty] private bool _reexport;
    /// <summary>From the last check: a newer version, <see cref="Checker.Unknown"/>, or null.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(NewerText), nameof(State), nameof(StateText))] private string? _newer;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(State), nameof(StateText), nameof(Tip))] private string? _error;
    /// <summary>The technical cause behind <see cref="Error"/>, shown in the pill's tooltip.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Tip))] private string? _errorDetail;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(State), nameof(StateText))] private int? _progress;

    public bool IsManual => UpdateSources.KindOf(Item.Source) == UpdateSourceKind.Manual;
    public string SourceText => UpdateSources.KindOf(Item.Source) switch
    {
        UpdateSourceKind.Winget => "winget: " + Fetcher.WingetId(Item.Source),
        UpdateSourceKind.Url => "Link hãng",
        _ => "Tải tay",
    };
    public string Downloaded => Item.LastVersion ?? "—";
    public string NewerText => Newer ?? "—";
    public bool HasNew => Newer is not null and not Checker.Unknown;

    const string Gone = "tệp đã tải không còn — bấm Tải về lại", GoneManual = "tệp đã thêm không còn — bấm Thêm tệp… để chọn lại";

    /// <summary>The row's error, or a downloaded file not yet exported that is no longer on disk.</summary>
    string? ShownError => Error ?? (Item is { LastItem: not null, LastVersion: { } v } && Item.LastExportedVersion != v && !File.Exists(Item.LastFile) ? (IsManual ? GoneManual : Gone) : null);

    public RowState State =>
        ShownError is not null ? RowState.Error
        : Progress is not null ? RowState.Downloading
        : HasNew ? RowState.New
        : Item.LastVersion is null || Item.LastItem is null ? RowState.None
        : Item.LastExportedVersion == Item.LastVersion ? RowState.Exported
        : Item.Unsigned ? RowState.Unverified
        : RowState.NotExported;

    public string StateText => State switch
    {
        RowState.Error => "Lỗi: " + ShownError,
        RowState.Downloading => $"Đang tải {Progress}%",
        RowState.New => "Có bản mới",
        RowState.NotExported => "Đã tải, chưa xuất",
        RowState.Unverified => Strings.ImportUnverified,
        RowState.Exported => "Đã xuất",
        _ => "—",
    };

    public string Tip => ErrorDetail is { } d && State == RowState.Error ? StateText + Environment.NewLine + d : StateText;
}

public enum DriverRowState { Waiting, Searching, Found, NotFound, Error }

/// <summary>One device of the opened thieu-driver-*.json and what the catalog search gave.</summary>
public sealed partial class DriverRow(DriverWantRow want, int stt, string? group = null) : ObservableObject
{
    /// <summary>"Máy in" / "Máy scan" over the first row of each kind.</summary>
    public string? Group { get; } = group;
    public DriverWantRow Want { get; } = want;
    public int Stt { get; } = stt;
    public string HardwareId => Want.HardwareIds.FirstOrDefault() ?? Want.Key;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(State), nameof(Text), nameof(Hint))] private bool _searching;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(State), nameof(Text), nameof(Hint))] private DriverFetchResult? _result;

    public DriverRowState State => Searching ? DriverRowState.Searching
        : Result is null ? DriverRowState.Waiting
        : Result.Info is not null ? DriverRowState.Found
        : Result.State is DriverFetch.NotFound or DriverFetch.UpToDate ? DriverRowState.NotFound
        : DriverRowState.Error;

    public string Text => State switch { DriverRowState.Searching => "Đang tìm…", DriverRowState.Waiting => "—", _ => Result!.State };
    public string? Hint => Result?.Info is { } i ? $"bản {InfFile.SplitDriverVer(i.DriverVer).Version?.ToString() ?? "?"} · Microsoft WHQL" : null;
}

/// <summary>"Theo dõi phần mềm": the watch list of SecureInstaller Cập nhật — add, check, download, export (spec §5.1).
/// Downloaded files are only read, never run.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    readonly WatchStore _store;
    readonly string _downloadDir;
    readonly HttpClient _http;
    readonly Func<CancellationToken, Task<WingetIndex>> _loadIndex;
    WingetIndex? _index;

    public MainViewModel(WatchStore store, string downloadDir, HttpClient http, Func<CancellationToken, Task<WingetIndex>> loadIndex)
    {
        _store = store; _downloadDir = downloadDir; _http = http; _loadIndex = loadIndex;
        Ticks = new TickSet<WatchRow>(Refresh);
        FetchDriver = new DriverFetch(http, downloadDir).FetchAsync;
    }

    // UI seams, set by the window (tests set their own)
    public Func<AddWatchViewModel, Task<bool>> ShowAdd { get; set; } = _ => Task.FromResult(false);
    public Func<string?> PickFolder { get; set; } = () => null;
    public Func<string[]?> PickFiles { get; set; } = () => null;
    public Func<string, bool> Confirm { get; set; } = _ => false;
    public Action<string> OpenFolder { get; set; } = _ => { };
    public Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.Now;
    public Func<string?> PickDriverList { get; set; } = () => null;
    public Func<DriverWantRow, CancellationToken, Task<DriverFetchResult>> FetchDriver { get; set; }

    public TickSet<WatchRow> Ticks { get; }
    [ObservableProperty] private string? _status;
    /// <summary>The zip of the last export: shows "Mở thư mục".</summary>
    [ObservableProperty] private string? _exportedZip;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(AddCommand), nameof(AddFilesCommand), nameof(CheckCommand),
        nameof(DownloadCommand), nameof(ExportCommand), nameof(RemoveCommand), nameof(OpenDriversCommand))]
    private bool _busy;

    bool Idle => !Busy;
    bool CanDownload => Idle && DownloadTargets.Count > 0;
    bool CanRemove => Idle && Ticks.TickedCount > 0;

    /// <summary>Ticked rows when some are ticked, otherwise every row with a newer version; manual rows never download.</summary>
    List<WatchRow> DownloadTargets => (Ticks.TickedCount > 0 ? Ticks.Ticked : Ticks.Rows.Where(r => r.Newer is not null)).Where(r => !r.IsManual).ToList();
    public string DownloadLabel => $"Tải về ({DownloadTargets.Count})";

    void Refresh()
    {
        OnPropertyChanged(nameof(DownloadLabel));
        DownloadCommand.NotifyCanExecuteChanged();
        RemoveCommand.NotifyCanExecuteChanged();
    }

    public void Load()
    {
        try { Directory.Delete(Path.Combine(_downloadDir, AddWatchViewModel.StagingDir), true); } catch { }   // left by a crash mid-add
        Ticks.Show(_store.Load().Select(w => new WatchRow(w)));
    }

    void Save() => _store.Save(Ticks.Rows.Select(r => r.Item));

    async Task<WingetIndex> Index(CancellationToken ct) => _index ??= await _loadIndex(ct);

    async Task Run(Func<Task> work)
    {
        Busy = true;
        ExportedZip = null;
        try { await work(); }
        catch (Exception ex) { Status = "Lỗi: " + ex.Message; }
        finally { Busy = false; Refresh(); }
    }

    [RelayCommand(CanExecute = nameof(Idle))]
    Task Add() => Run(async () =>
    {
        var d = new AddWatchViewModel(Index, _http, _downloadDir, Ticks.Rows.Select(r => r.Item).ToList());
        if (!await ShowAdd(d) || d.Result is not { } w) { d.Discard(); return; }
        Upsert(w);
        Status = null;
    });

    /// <summary>A program already watched under the same source (or a manual one of the same name) is refreshed, not doubled.</summary>
    void Upsert(WatchItem w)
    {
        var row = Ticks.Rows.FirstOrDefault(r => string.Equals(r.Item.Key, w.Key, StringComparison.OrdinalIgnoreCase)
            || UpdateSources.KindOf(w.Source) != UpdateSourceKind.Manual && string.Equals(r.Item.Source, w.Source, StringComparison.OrdinalIgnoreCase));
        if (row is null) Ticks.Show(Ticks.Rows.Append(new WatchRow(w)));
        else { row.Item = w with { Key = row.Item.Key, LastItem = w.LastItem is { } li ? li with { Key = row.Item.Key } : null }; row.Newer = null; row.Error = null; row.ErrorDetail = null; }
        Save();
    }

    [RelayCommand(CanExecute = nameof(Idle))]
    Task AddFiles() => PickFiles() is { Length: > 0 } files ? AddFilesAsync(files) : Task.CompletedTask;

    /// <summary>"Thêm tệp…" and drag-drop (source 3): each .exe/.msi is copied into tai-ve\ and becomes or refreshes a manual item.</summary>
    public Task AddFilesAsync(IEnumerable<string> paths) => Run(async () =>
    {
        var problems = new List<string>();
        var added = 0;
        foreach (var src in paths.Where(p => Path.GetExtension(p).ToLowerInvariant() is ".exe" or ".msi"))
        {
            var name = Path.GetFileName(src);
            try
            {
                var (product, version, code) = InstallerInfoReader.Read(src);
                if (version is null) { problems.Add($"Không đọc được phiên bản trong tệp {name} — không nhận."); continue; }
                var title = product ?? Path.GetFileNameWithoutExtension(name);
                var old = Ticks.Rows.Select(r => r.Item).FirstOrDefault(i => i.Source == UpdateSources.Manual
                    && string.Equals(i.Name, title, StringComparison.CurrentCultureIgnoreCase));
                var sig = Authenticode.Read(src);
                var signer = sig is { Valid: true } ? sig.Name : null;
                if (old?.Signer is { } must && signer != must)
                { problems.Add($"Tệp {name}: chữ ký không đúng hãng {must} — không nhận."); continue; }
                var key = old?.Key ?? UniqueKey(name);
                var dir = Path.Combine(_downloadDir, Fetcher.Safe(key));
                Directory.CreateDirectory(dir);
                var dst = Path.Combine(dir, name);
                await Task.Run(() => File.Copy(src, dst, true));
                var msi = Path.GetExtension(dst).Equals(".msi", StringComparison.OrdinalIgnoreCase);
                var sha = await Task.Run(() => Sha(dst));
                var item = new UpdateItem(key, UpdateSources.Manual, title, null, version, name, sha, signer, signer is null,
                    InstallerKindDetector.Detect(dst).ToString(), code, msi ? InstallerInfoReader.ReadUpgradeCode(dst) : null, null);
                Upsert(new WatchItem(key, UpdateSources.Manual, title, old?.Signer ?? signer, (old?.Signer ?? signer) is null, version, sha, dst,
                    old?.LastExportedVersion, null, null, new FileInfo(dst).Length, item));
                added++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { problems.Add($"{name}: {ex.Message}"); }   // one bad file never stops the rest
        }
        Status = string.Join(" ", problems.Prepend(added > 0 ? $"Đã thêm {added} tệp." : null).Where(s => s is not null));
    });

    string UniqueKey(string name)
    {
        var key = name;
        for (var k = 2; Ticks.Rows.Any(r => string.Equals(Fetcher.Safe(r.Item.Key), Fetcher.Safe(key), StringComparison.OrdinalIgnoreCase)); k++) key = $"{name} ({k})";
        return key;
    }

    static string Sha(string path)
    {
        using var s = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
    }

    List<WatchRow> Targets() => (Ticks.TickedCount > 0 ? Ticks.Ticked : Ticks.Rows).Where(r => !r.IsManual).ToList();

    [RelayCommand(CanExecute = nameof(Idle))]
    Task Check() => Run(async () =>
    {
        var rows = Targets();
        Checker checker;
        try
        {
            if (rows.Any(r => UpdateSources.KindOf(r.Item.Source) == UpdateSourceKind.Winget)) _index = await _loadIndex(default);   // fresh catalog
            checker = new Checker(_http, _index);
        }
        catch (Exception ex)
        {
            foreach (var r in rows.Where(r => UpdateSources.KindOf(r.Item.Source) == UpdateSourceKind.Winget)) { r.Error = Fetcher.Why(ex); r.ErrorDetail = ex.Message; }
            checker = new Checker(_http, null);
            rows = rows.Where(r => r.Error is null).ToList();
        }
        foreach (var r in rows)
        {
            r.Error = null;
            try { r.Newer = await checker.NewerVersionAsync(r.Item, default); }
            catch (Exception ex) { r.Newer = null; r.Error = Fetcher.Why(ex); r.ErrorDetail = ex.Message; }   // one failing program never stops the others
        }
        Status = $"Đã kiểm tra lúc {Now():HH:mm} · {Ticks.Rows.Count(r => r.HasNew)} phần mềm có bản mới";
    });

    [RelayCommand(CanExecute = nameof(CanDownload))]
    Task Download() => Run(async () =>
    {
        var rows = DownloadTargets;
        WingetIndex? index = null;
        if (rows.Any(r => UpdateSources.KindOf(r.Item.Source) == UpdateSourceKind.Winget))
            try { index = await Index(default); } catch { }   // Fetcher names the missing catalog per row
        var fetcher = new Fetcher(_http, _downloadDir, index);
        foreach (var r in rows)
        {
            r.Error = null;
            r.Progress = 0;
            try
            {
                var res = await fetcher.FetchAsync(r.Item, default, new Progress<int>(p => { if (r.Progress is not null) r.Progress = p; }));
                if (res.Problem is not null) { r.Error = res.Problem; r.ErrorDetail = res.Detail; continue; }
                r.Item = res.Updated;
                r.Newer = null;
                Save();
            }
            catch (Exception ex) { r.Error = Fetcher.Why(ex); r.ErrorDetail = ex.Message; }
            finally { r.Progress = null; }
        }
    });

    [RelayCommand(CanExecute = nameof(Idle))]
    Task Export() => Run(async () =>
    {
        var rows = Ticks.Rows.Where(r => r.Item is { LastItem: not null, LastVersion: not null, LastFile: { } f } && File.Exists(f)
            && (r.Reexport || r.Item.LastExportedVersion != r.Item.LastVersion)).ToList();
        var drivers = Drivers.Where(d => d.Result is { Info: not null, Folder: { } f } && Directory.Exists(f)).ToList();
        if (rows.Count == 0 && drivers.Count == 0) { Status = "Không có bản mới nào để xuất."; ExportedZip = null; return; }
        if (PickFolder() is not { } folder) return;
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = rows.Select(r => (Item: r.Item.LastItem! with { File = Unique(r.Item.LastItem!.File, used) }, Path: r.Item.LastFile!)).ToList();
        foreach (var d in drivers)
        {
            var (item, path) = await Task.Run(() => DriverFetch.Pack(d.Want, d.Result!));
            items.Add((item with { File = Unique(item.File, used) }, path));
        }
        var zip = await Task.Run(() => UpdateBundle.Write(folder, Now(), items));
        foreach (var r in rows) { r.Item = r.Item with { LastExportedVersion = r.Item.LastVersion }; r.Reexport = false; }
        Save();
        ExportedZip = zip;
        Status = drivers.Count > 0 ? $"Đã xuất {rows.Count} phần mềm, {drivers.Count} driver vào {zip}" : $"Đã xuất {rows.Count} phần mềm vào {zip}";
    });

    /// <summary>Two programs may serve the same file name (setup.exe): later ones become setup-2.exe, setup-3.exe… in the bundle.</summary>
    static string Unique(string file, HashSet<string> used)
    {
        var name = file;
        for (var n = 2; !used.Add(name); n++) name = $"{Path.GetFileNameWithoutExtension(file)}-{n}{Path.GetExtension(file)}";
        return name;
    }

    public ObservableCollection<DriverRow> Drivers { get; } = new();
    /// <summary>The opened list's file name, shown in the card heading; null = no card.</summary>
    [ObservableProperty] private string? _driverFile;
    CancellationTokenSource? _driverCts;

    [RelayCommand(CanExecute = nameof(Idle))]
    Task OpenDrivers() => PickDriverList() is { } file ? OpenDriversAsync(file) : Task.CompletedTask;

    /// <summary>Loads the admin's thieu-driver-*.json and searches every device at once, one after another; "Hủy" stops the rest.</summary>
    public Task OpenDriversAsync(string file) => Run(async () =>
    {
        DriverWantList? list;
        try { list = JsonSerializer.Deserialize<DriverWantList>(await File.ReadAllTextAsync(file), Json.Options); }
        catch (JsonException) { list = null; }
        var devices = list?.Devices?.Where(d => d is { Key: not null, Name: not null, HardwareIds: not null, CompatibleIds: not null }).ToList();
        if (devices is not { Count: > 0 }) { Status = $"Lỗi: {Path.GetFileName(file)} không phải danh sách driver đọc được."; return; }
        Drivers.Clear();
        foreach (var kind in devices.GroupBy(d => d.Kind).OrderBy(g => g.Key != DeviceKind.Printer))
            foreach (var (d, n) in kind.Select((d, n) => (d, n)))
                Drivers.Add(new DriverRow(d, n + 1, n > 0 ? null : $"{(d.Kind == DeviceKind.Scanner ? "Máy scan" : "Máy in")} ({kind.Count()})"));
        DriverFile = Path.GetFileName(file);
        Status = null;
        _driverCts = new CancellationTokenSource();
        CancelDriversCommand.NotifyCanExecuteChanged();
        try
        {
            foreach (var r in Drivers)
            {
                if (_driverCts.IsCancellationRequested) break;
                r.Searching = true;
                try { r.Result = await FetchDriver(r.Want, _driverCts.Token); }
                catch (OperationCanceledException) { break; }
                finally { r.Searching = false; }
            }
        }
        finally
        {
            _driverCts.Dispose();
            _driverCts = null;
            CancelDriversCommand.NotifyCanExecuteChanged();
        }
        Status = $"Đã tải {Drivers.Count(d => d.State == DriverRowState.Found)} / {Drivers.Count} driver.";
    });

    bool CanCancelDrivers => _driverCts is not null;

    [RelayCommand(CanExecute = nameof(CanCancelDrivers))]
    void CancelDrivers() => _driverCts?.Cancel();

    [RelayCommand]
    void OpenExported() { if (ExportedZip is { } z) OpenFolder(z); }

    [RelayCommand(CanExecute = nameof(CanRemove))]
    void Remove()
    {
        var ticked = Ticks.Ticked;
        if (!Confirm($"Xóa {ticked.Count} phần mềm khỏi danh sách theo dõi?")) return;
        Ticks.Show(Ticks.Rows.Except(ticked));
        Save();
    }
}
