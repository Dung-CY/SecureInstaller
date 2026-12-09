using System.IO.Compression;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.App.ViewModels;
using Installer.Core;
using Installer.Core.Platform;
using Installer.Core.Updates;
using Installer.Updater.Watch;
using Installer.Updater.Winget;

namespace Installer.Updater.ViewModels;

public enum AddState { None, Busy, Signed, Unsigned, Unsupported, Failed, Blocked }

/// <summary>"Thêm phần mềm": pick a winget package or paste a vendor link; the installer is downloaded (never run) into a staging folder
/// (tai-ve\_them\&lt;guid&gt;) and its signer shown. Thêm = the admin confirmed that signer: only then is the file moved into the item's
/// folder and <see cref="Result"/> set. Hủy, closing, or another choice deletes the staging folder.</summary>
public sealed partial class AddWatchViewModel : DialogViewModel
{
    public const string StagingDir = "_them";

    readonly Func<CancellationToken, Task<WingetIndex>> _index;
    readonly HttpClient _http;
    readonly string _downloadDir;
    readonly IReadOnlyList<WatchItem> _watched;
    WingetIndex? _idx;
    CancellationTokenSource? _cts;
    int _gen;
    (FetchResult Res, string Stage, WatchItem? Old)? _fetched;
    string? _zipLink, _usedLink;

    /// <param name="watched">The current watch list: a program already watched keeps its key and its confirmed signer.</param>
    public AddWatchViewModel(Func<CancellationToken, Task<WingetIndex>> index, HttpClient http, string downloadDir, IReadOnlyList<WatchItem> watched)
    {
        _index = index; _http = http; _downloadDir = downloadDir; _watched = watched;
    }

    protected override IEnumerable<ITickRow> Shown => Array.Empty<ITickRow>();   // the results are a single choice, not a tick list

    [ObservableProperty] private string _query = "";
    [ObservableProperty] private IReadOnlyList<WingetHit> _hits = Array.Empty<WingetHit>();
    [ObservableProperty] private WingetHit? _chosen;
    [ObservableProperty] private string _link = "";
    [ObservableProperty] private IReadOnlyList<string> _zipEntries = Array.Empty<string>();
    [ObservableProperty] private string? _zipEntry;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanAdd), nameof(IsBusy)), NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private AddState _state;
    /// <summary>"Hãng ký số: … ✓", the unsigned warning, or the reason nothing can be added.</summary>
    [ObservableProperty] private string? _message;
    /// <summary>Orange line under the signer when the file was taken on its signature only (it is not the build winget lists).</summary>
    [ObservableProperty] private string? _driftNote;

    public bool CanAdd => State is AddState.Signed or AddState.Unsigned;
    public bool IsBusy => State == AddState.Busy;
    public bool IsZip => ZipEntries.Count > 0;
    public string? SignerText => State == AddState.Signed ? Message : null;
    partial void OnZipEntriesChanged(IReadOnlyList<string> value) => OnPropertyChanged(nameof(IsZip));
    partial void OnMessageChanged(string? value) => OnPropertyChanged(nameof(SignerText));

    /// <summary>The confirmed item; null until Thêm.</summary>
    public WatchItem? Result { get; private set; }

    [RelayCommand]
    async Task Search()
    {
        try
        {
            _idx = await _index(default);
            Hits = _idx.Search(Query);
            if (Hits.Count == 0) Show(AddState.Failed, "Không tìm thấy trong danh mục winget.");
            else if (State == AddState.Failed) Show(AddState.None, null);
        }
        catch (Exception ex) { Show(AddState.Failed, "Lỗi: " + Fetcher.Why(ex)); }
    }

    [RelayCommand]
    Task Choose(WingetHit hit)
    {
        Chosen = hit;
        _usedLink = null;
        return Fetch(UpdateSources.Winget(hit.Id), hit.Id, hit.Name);
    }

    /// <summary>The pasted link: a .zip link first lists its .exe/.msi entries to pick from; any other link is fetched at once.</summary>
    [RelayCommand]
    async Task UseLink()
    {
        var link = Link.Trim();
        if (link == _usedLink || !Uri.TryCreate(link, UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http")) return;
        _usedLink = link;   // Enter and leaving the box both land here: fetch once
        Chosen = null;
        ZipEntries = Array.Empty<string>();
        var file = Uri.UnescapeDataString(u.AbsolutePath.Split('/')[^1]);
        if (!file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) { await Fetch(UpdateSources.Url(link, null), file, Path.GetFileNameWithoutExtension(file)); return; }
        // shortcut: a zip is downloaded once to list it and again by the Fetcher; cache it if vendor zips get large
        var (gen, ct) = Start();
        Show(AddState.Busy, null);
        var stage = NewStage();
        try
        {
            var tmp = Path.Combine(stage, "list.zip");
            await using (var s = await _http.GetStreamAsync(link, ct))
            await using (var f = File.Create(tmp)) await s.CopyToAsync(f, ct);
            if (gen != _gen) return;
            using var z = ZipFile.OpenRead(tmp);
            ZipEntries = z.Entries.Select(e => e.FullName).Where(n => Path.GetExtension(n).ToLowerInvariant() is ".exe" or ".msi").ToList();
            _zipLink = link;
            Show(ZipEntries.Count == 0 ? AddState.Failed : AddState.None, ZipEntries.Count == 0 ? $"Tệp nén {file} không có tệp .exe hay .msi." : null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (gen == _gen) { Show(AddState.Failed, $"Không tải được {file}: {Fetcher.Why(ex)}"); }
        finally { Delete(stage); }
    }

    partial void OnZipEntryChanged(string? value)
    {
        if (value is not null && _zipLink is not null)
            _ = Fetch(UpdateSources.Url(_zipLink, value), Path.GetFileName(value), Path.GetFileNameWithoutExtension(value));
    }

    /// <summary>A new fetch: the previous one is cancelled and its staged file dropped.</summary>
    (int Gen, CancellationToken Ct) Start()
    {
        Discard();
        _cts = new CancellationTokenSource();
        return (++_gen, _cts.Token);
    }

    string NewStage()
    {
        var d = Path.Combine(_downloadDir, StagingDir, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    static void Delete(string dir) { try { Directory.Delete(dir, true); } catch { } }

    WatchItem? Watched(string source) =>
        _watched.FirstOrDefault(w => UpdateSources.KindOf(source) != UpdateSourceKind.Manual && string.Equals(w.Source, source, StringComparison.OrdinalIgnoreCase));

    async Task Fetch(string source, string key, string name)
    {
        var (gen, ct) = Start();
        Show(AddState.Busy, null);
        var old = Watched(source);
        // An unsigned program stays unsigned; a signed one is fetched as new so the file's own signer can be compared below.
        var draft = new WatchItem(key, source, old?.Name ?? name, null, old?.Unsigned ?? false, null, null, null, null, null, null, null);
        var stage = NewStage();
        FetchResult res;
        try { res = await new Fetcher(_http, stage, _idx).FetchAsync(draft, ct, confirming: true); }
        catch (OperationCanceledException) { Delete(stage); return; }
        if (gen != _gen) { Delete(stage); return; }   // a newer choice or a close came first
        if (res.Problem is not null || res.Item is null)
        {
            Delete(stage);
            var unsupported = res.Problem?.EndsWith(Strings.UpdaterNoInstaller) == true;
            Show(unsupported ? AddState.Unsupported : AddState.Failed, unsupported ? Strings.UpdaterNoInstaller : res.Problem);
            return;
        }
        // a link item is named by the program inside its file
        if (old is null && UpdateSources.KindOf(source) == UpdateSourceKind.Url && InstallerInfoReader.Read(res.FilePath!).Name is { } product)
            res = res with { Updated = res.Updated with { Name = product }, Item = res.Item with { Name = product } };
        _fetched = (res, stage, old);
        if (old?.Signer is { } must && res.Item.Signer != must)
        {
            Show(AddState.Blocked, $"Khác hãng ký đã xác nhận: {must} — muốn đổi hãng thì xóa phần mềm khỏi danh sách rồi thêm lại.");
            return;
        }
        if (res.Item.Signer is { } signer)
            Show(AddState.Signed, $"Hãng ký số: {signer} ✓" + (res.Item.Publisher is { } p ? $" · Hãng theo winget: {p}" : ""));
        else Show(AddState.Unsigned, $"Tệp không có chữ ký số — {Strings.ImportUnverified}. Vẫn thêm?");
        DriftNote = res.DriftFrom is { } listed ? $"Tệp khác bản winget liệt kê ({listed}) — chỉ xác minh bằng chữ ký" : null;
    }

    void Show(AddState state, string? message) { State = state; Message = message; DriftNote = null; }

    /// <summary>Thêm: the staged file moves into tai-ve\&lt;key&gt;\ (a new key never shared with another program).</summary>
    [RelayCommand(CanExecute = nameof(CanAdd))]
    void Confirm()
    {
        if (_fetched is not { Res.Item: { } item } f) return;
        var key = f.Old?.Key ?? UniqueKey(f.Res.Updated.Key);
        var from = Path.Combine(f.Stage, Fetcher.Safe(f.Res.Updated.Key));
        var to = Path.Combine(_downloadDir, Fetcher.Safe(key));
        var file = Path.Combine(to, Path.GetRelativePath(from, f.Res.FilePath!));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.Move(f.Res.FilePath!, file, true);
        Result = f.Res.Updated with
        {
            Key = key, LastFile = file, LastItem = item with { Key = key },
            // a confirmed signer stays; an unsigned program whose file is now signed is pinned to that signer (stricter)
            Signer = f.Old?.Signer ?? item.Signer,
            Unsigned = (f.Old?.Signer ?? item.Signer) is null,
            LastExportedVersion = f.Old?.LastExportedVersion,   // an export of the same version stays done
        };
        Delete(f.Stage);
        _fetched = null;
        Close?.Invoke(true);
    }

    string UniqueKey(string key)
    {
        var k = key;
        for (var n = 2; _watched.Any(w => string.Equals(Fetcher.Safe(w.Key), Fetcher.Safe(k), StringComparison.OrdinalIgnoreCase)); n++) k = $"{key} ({n})";
        return k;
    }

    /// <summary>Cancels a running fetch and drops a staged file nobody confirmed.</summary>
    public void Discard()
    {
        _gen++;
        _cts?.Cancel();
        if (_fetched is { } f) Delete(f.Stage);
        _fetched = null;
    }
}
