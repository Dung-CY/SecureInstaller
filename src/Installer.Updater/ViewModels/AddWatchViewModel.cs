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

public enum AddState { None, Busy, Signed, Unsigned, Unsupported, Failed }

/// <summary>"Thêm phần mềm": pick a winget package or paste a vendor link; the installer is downloaded (never run) and its signer
/// shown. Thêm = the admin confirmed that signer: only then does <see cref="Result"/> carry the item, with Signer or Unsigned set.</summary>
public sealed partial class AddWatchViewModel : DialogViewModel
{
    readonly Func<CancellationToken, Task<WingetIndex>> _index;
    readonly HttpClient _http;
    readonly string _downloadDir;
    Fetcher _fetcher;
    FetchResult? _fetched;
    string? _zipLink, _usedLink;

    public AddWatchViewModel(Func<CancellationToken, Task<WingetIndex>> index, Fetcher fetcher, HttpClient http, string downloadDir)
    {
        _index = index; _fetcher = fetcher; _http = http; _downloadDir = downloadDir;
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
            var idx = await _index(default);
            _fetcher = new Fetcher(_http, _downloadDir, idx);
            Hits = idx.Search(Query);
            if (Hits.Count == 0) Show(AddState.Failed, "Không tìm thấy trong danh mục winget.");
            else if (State == AddState.Failed) Show(AddState.None, null);
        }
        catch (Exception ex) { Show(AddState.Failed, "Lỗi: " + ex.Message); }
    }

    [RelayCommand]
    Task Choose(WingetHit hit)
    {
        Chosen = hit;
        _usedLink = null;
        return Fetch(new WatchItem(hit.Id, UpdateSources.Winget(hit.Id), hit.Name, null, false, null, null, null, null, null, null, null));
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
        if (!file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) { await Fetch(LinkItem(link, null, file)); return; }
        // shortcut: a zip is downloaded once to list it and again by the Fetcher; cache it if vendor zips get large
        Show(AddState.Busy, null);
        var tmp = Path.Combine(_downloadDir, "_them", Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(tmp)!);
            await using (var s = await _http.GetStreamAsync(link))
            await using (var f = File.Create(tmp)) await s.CopyToAsync(f);
            using var z = ZipFile.OpenRead(tmp);
            ZipEntries = z.Entries.Select(e => e.FullName).Where(n => Path.GetExtension(n).ToLowerInvariant() is ".exe" or ".msi").ToList();
            _zipLink = link;
            Show(ZipEntries.Count == 0 ? AddState.Failed : AddState.None, ZipEntries.Count == 0 ? $"Tệp nén {file} không có tệp .exe hay .msi." : null);
        }
        catch (Exception ex) { Show(AddState.Failed, $"Không tải được {file}: {ex.Message}"); }
        finally { try { File.Delete(tmp); } catch { } }
    }

    partial void OnZipEntryChanged(string? value)
    {
        if (value is not null && _zipLink is not null) _ = Fetch(LinkItem(_zipLink, value, Path.GetFileName(value)));
    }

    static WatchItem LinkItem(string link, string? entry, string file) =>
        new(file, UpdateSources.Url(link, entry), Path.GetFileNameWithoutExtension(file), null, false, null, null, null, null, null, null, null);

    async Task Fetch(WatchItem draft)
    {
        Discard();
        Show(AddState.Busy, null);
        var res = await _fetcher.FetchAsync(draft, default, confirming: true);
        if (res.Problem is not null)
        {
            Show(res.Problem.EndsWith(Strings.UpdaterNoInstaller) ? AddState.Unsupported : AddState.Failed,
                res.Problem.EndsWith(Strings.UpdaterNoInstaller) ? Strings.UpdaterNoInstaller : res.Problem);
            return;
        }
        if (res.Item is null) { Show(AddState.Failed, res.Problem); return; }
        // a link item is named by the program inside its file
        if (UpdateSources.KindOf(draft.Source) == UpdateSourceKind.Url && InstallerInfoReader.Read(res.FilePath!).Name is { } product)
            res = res with { Updated = res.Updated with { Name = product, LastItem = res.Item with { Name = product } }, Item = res.Item with { Name = product } };
        _fetched = res;
        if (res.Item.Signer is { } signer) Show(AddState.Signed, $"Hãng ký số: {signer} ✓");
        else Show(AddState.Unsigned, $"Tệp không có chữ ký số — {Strings.ImportUnverified}. Vẫn thêm?");
    }

    void Show(AddState state, string? message) { State = state; Message = message; }

    [RelayCommand(CanExecute = nameof(CanAdd))]
    void Confirm()
    {
        if (_fetched?.Item is not { } item) return;
        Result = _fetched.Updated with { Signer = item.Signer, Unsigned = item.Signer is null };
        Close?.Invoke(true);
    }

    /// <summary>Drops a fetched file nobody confirmed: nothing of it is kept.</summary>
    public void Discard()
    {
        if (_fetched?.FilePath is { } f && Result is null) try { File.Delete(f); } catch { }
        _fetched = null;
    }
}
