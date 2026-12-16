using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core;
using Installer.Core.Errors;
using Installer.Core.Model;
using Installer.Core.Platform;
using Installer.Core.Updates;
using Installer.Core.Vault;

namespace Installer.App.ViewModels;

public enum ExistingAction { Keep, Replace, Remove }

/// <summary>A file already stored in the package being edited: kept by default, replaceable or removable.</summary>
public sealed partial class ExistingFileRow : ObservableObject
{
    private readonly Func<string?> _pick;
    private readonly Action? _onKeep;

    public ExistingFileRow(string kind, string name, bool canRemove, Func<string?> pick, Action? onKeep = null)
    {
        Kind = kind; Name = name; CanRemove = canRemove; _pick = pick; _onKeep = onKeep;
    }

    public string Kind { get; }
    public string Name { get; }
    public bool CanRemove { get; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsKeep), nameof(IsReplace), nameof(IsRemoved), nameof(ReplacementName))]
    private ExistingAction _action;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ReplacementName))] private string? _replacement;
    public bool IsKeep => Action == ExistingAction.Keep;
    public bool IsReplace => Action == ExistingAction.Replace;
    public bool IsRemoved => Action == ExistingAction.Remove;
    public string? ReplacementName => Action == ExistingAction.Replace && Replacement is not null ? "→ " + Path.GetFileName(Replacement) : null;

    [RelayCommand] private void Keep() { Replacement = null; Action = ExistingAction.Keep; _onKeep?.Invoke(); }
    [RelayCommand]
    private void Replace()
    {
        if (_pick() is not { Length: > 0 } p) return;
        Replacement = p; Action = ExistingAction.Replace;
    }
    [RelayCommand(CanExecute = nameof(CanRemove))] private void Remove() { Replacement = null; Action = ExistingAction.Remove; _onKeep?.Invoke(); }
}

/// <summary>
/// One script slot (trước cài / sau cài / gỡ). The content is typed or loaded from a file and saved as a script file;
/// a slot with content is locked until "Sửa" so stray typing cannot change it. Editing a package shows the stored
/// content; an older package that never stored it shows a note and keeps its file unless the slot is rewritten or cleared.
/// </summary>
public sealed record InstallOrderOption(InstallOrder Value, string Label);
public sealed record UpdateSourceOption(string Value, string Label);

public sealed partial class ScriptBox : ObservableObject
{
    private readonly Func<string?> _pickFile;
    private readonly Action<string> _onError;
    private string _backup = "";

    public ScriptBox(string title, string baseName, Func<string?> pickFile, Action<string> onError,
        string? original = null, string? oldFile = null)
    {
        Title = title; BaseName = baseName; _pickFile = pickFile; _onError = onError;
        Original = original; OldFile = oldFile;
        _text = original ?? "";
        _isLocked = original is not null || oldFile is not null;
    }

    public string Title { get; }
    public string BaseName { get; }
    /// <summary>Content stored with the package when it was opened; null for a new slot or an older package.</summary>
    public string? Original { get; }
    /// <summary>The stored script file (edit only); kept as is unless the content changes or the slot is cleared.</summary>
    public string? OldFile { get; }
    /// <summary>Extension of a loaded .ps1/.cmd/.bat, so the script keeps running the way it was written.</summary>
    public string? Ext { get; private set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowPlaceholder), nameof(IsFolded), nameof(ShowBox))] private string _text;
    /// <summary>An empty script folds to one line ("Viết…"); writing, loading a file or this flag opens its box.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsFolded), nameof(ShowBox))] private bool _expanded;
    public bool IsFolded => !Expanded && Text.Length == 0 && !ShowPlaceholder;
    [RelayCommand] private void Open() => Expanded = true;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsEditing), nameof(ShowPlaceholder), nameof(ShowBox), nameof(IsFolded))] private bool _isLocked;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsEditing))] private bool _unlocked;
    private bool _removed;

    /// <summary>Opened with "Sửa": shows Hủy / Xong instead of Chọn file / Sửa / Xóa.</summary>
    public bool IsEditing => Unlocked && !IsLocked;
    bool HasStoredFileOnly => OldFile is not null && Original is null && !_removed;
    /// <summary>An older package's script whose content was never stored: a note instead of an empty box.</summary>
    public bool ShowPlaceholder => IsLocked && Text.Length == 0 && HasStoredFileOnly;
    public bool ShowBox => !ShowPlaceholder && !IsFolded;
    public string PlaceholderText => $"Script {OldFile} có sẵn trong gói từ trước khi có tính năng này — không xem được nội dung. Để nguyên thì vẫn giữ; bấm Sửa để viết lại.";

    void Lock() { IsLocked = Text.Length > 0 || HasStoredFileOnly; Unlocked = false; OnPropertyChanged(nameof(ShowPlaceholder)); OnPropertyChanged(nameof(ShowBox)); }

    [RelayCommand] private void Edit() { _backup = Text; IsLocked = false; Unlocked = true; }
    /// <summary>Xong with nothing typed behaves like Hủy: only Xóa removes a script.</summary>
    [RelayCommand] private void Done() { if (Text.Trim().Length == 0) Text = _backup; Lock(); }
    [RelayCommand] private void Cancel() { Text = _backup; Lock(); }
    [RelayCommand] private void Clear() { Text = ""; Ext = null; _removed = true; IsLocked = false; Unlocked = false; }

    [RelayCommand]
    private void PickFile()
    {
        if (_pickFile() is not { Length: > 0 } p) return;
        try { Text = File.ReadAllText(p); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _onError(ErrorText.ForUser(ex)); return; }
        var ext = Path.GetExtension(p).ToLowerInvariant();
        Ext = Installer.Core.Install.ScriptRunner.Extensions.Contains(ext) ? ext : null;
        Lock();
    }

    /// <summary>Changed or new content → a new script file to package; untouched stored script → its name to keep; else nothing.</summary>
    internal (string? NewPath, string? Kept) Resolve()
    {
        if (Text.Trim().Length > 0)
            return Original is not null && Text == Original && OldFile is not null ? (null, OldFile) : (WriteTemp(), null);
        return HasStoredFileOnly ? (null, OldFile) : (null, null);
    }

    string WriteTemp()
    {
        var dir = Path.Combine(Path.GetTempPath(), "SI_script_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, BaseName + (Ext ?? (PackageEditorViewModel.LooksLikePowerShell(Text) ? ".ps1" : ".cmd")));
        // WPF multiline text already uses CRLF. Windows PowerShell 5.1 reads a BOM-less .ps1 as ANSI and garbles Vietnamese.
        File.WriteAllText(path, Text, new System.Text.UTF8Encoding(path.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase)));
        return path;
    }
}

/// <summary>Add/edit form for one package; produces a <see cref="PackageDraft"/> so admins never hand-write manifest.json.</summary>
public partial class PackageEditorViewModel : ObservableObject
{
    static readonly Regex SafeId = new(@"^[A-Za-z0-9._-]+\z");
    static readonly Regex SafeVersion = new(@"^[A-Za-z0-9._-]+\z");
    static readonly Regex LeadingVersion = new(@"^\d+(\.\d+)*");
    private readonly List<PostAction> _postActions = new();
    private readonly List<string> _existingDocs = new();

    private readonly Func<string?> _pickFile;
    private readonly Func<IReadOnlyList<string>> _pickFiles;
    private readonly Func<PackageDraft, Task> _save;
    private readonly Action _onCancel;
    private readonly Func<string, (string? Name, string? Version, string? ProductCode)> _readInfo;
    private readonly Func<string, InstallerKind> _detectKind;
    private readonly Func<string?>? _pickFolder;
    // replaced after "Đổi hãng ký…" so a later save keeps the new signer (the info save starts from this entry)
    private PackageEntry? _existing;
    private readonly Func<PackageEntry, Func<Task<string>>?>? _changeSigner;
    private readonly InstallerType _origType;
    private readonly InstallerKind _origKind;
    private ExistingFileRow? _preRow, _postRow, _uninstRow;
    private bool _pickedUnknown;
    // Not editable: the MSI code is filled in on pick, and an existing uninstall spec is carried over untouched.
    private string? _productCode;
    private readonly UninstallSpec? _uninstall;
    static readonly Regex TrailingVersion = new(@"\s+v?\d+(\.\d+)*\z", RegexOptions.IgnoreCase);

    public PackageEditorViewModel(PackageEntry? existing, Func<string?> pickFile, Func<IReadOnlyList<string>> pickFiles,
        Func<PackageDraft, Task> save, Action onCancel,
        Func<string, (string?, string?, string?)>? readInfo = null, Func<string, InstallerKind>? detectKind = null,
        Func<string?>? pickFolder = null, string? dataRoot = null, Action<string>? openFolder = null,
        Func<string, string>? dataDirFor = null, Func<PackageEntry, Func<Task<string>>?>? changeSigner = null)
    {
        _dataDirFor = dataDirFor;
        _changeSigner = changeSigner;
        _pickFolder = pickFolder;
        _dataRoot = dataRoot;
        _openFolder = openFolder ?? (d => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(d) { UseShellExecute = true }));
        _pickFile = pickFile; _pickFiles = pickFiles; _save = save; _onCancel = onCancel;
        _readInfo = readInfo ?? (p => Installer.Core.Platform.InstallerInfoReader.Read(p));
        _detectKind = detectKind ?? InstallerKindDetector.Detect;
        // A Script package shows its main script in "Script sau khi cài" (where it was written); that slot then replaces
        // the main script instead of adding a hook.
        var t = existing?.Scripts;
        _postIsMain = existing is { InstallerType: InstallerType.Script, PostScript: null };
        PreScript = Box("Script trước khi cài", "truoc-cai", t?.Pre, existing?.PreScript);
        PostScript = _postIsMain ? Box("Script sau khi cài", "sau-cai", t?.Installer, existing!.InstallerFile)
                                 : Box("Script sau khi cài", "sau-cai", t?.Post, existing?.PostScript);
        UninstallScript = Box("Script gỡ", "go-cai", t?.Uninstall, existing?.UninstallScript);
        ScriptBoxes = new[] { PreScript, PostScript, UninstallScript };
        if (existing is null) return;

        IsEdit = true;
        _scriptTimeoutText = existing.ScriptTimeoutSec.ToString();
        _installOrder = existing.Order;
        _updateSource = UpdateSources.KindOf(existing.UpdateSource) switch
        {
            UpdateSourceKind.Manual => UpdateSources.Manual,
            UpdateSourceKind.External => UpdateSources.External,
            UpdateSourceKind.Pinned => UpdateSources.Pinned,
            _ => UpdateSources.Manual,
        };
        // winget:/url: are set by the Updater: shown and saved as stored, never taken from the (hidden) combo
        _fixedSource = UpdateSources.KindOf(existing.UpdateSource) is UpdateSourceKind.Winget or UpdateSourceKind.Url ? existing.UpdateSource : null;
        _uninstallBelowOn = !string.IsNullOrWhiteSpace(existing.UninstallBelow);
        _uninstallBelowText = existing.UninstallBelow ?? "";
        _existing = existing;
        _signer = existing.Signer;
        _postActions = existing.PostActions?.ToList() ?? new();
        _existingDocs = existing.Docs?.ToList() ?? new();
        _keepIconPngB64 = existing.IconPngB64;
        _id = existing.Id; _description = existing.Description ?? ""; _name = existing.Name; _version = existing.Version; _type = existing.InstallerType; _kind = existing.Kind;
        _silentArgs = existing.SilentArgs; _targetDir = existing.TargetDir; _timeoutText = existing.TimeoutSec.ToString();
        _productCode = existing.Detect?.ProductCode; _loadedRegex = existing.Detect?.DisplayNameRegex; _displayNameText = _loadedText = TextOf(_loadedRegex);
        var rules = (existing.Rules ?? new()).Select(r => r?.Type).ToHashSet();
        _blockIfWindowsCracked = rules.Contains("block_if_windows_cracked");
        _blockIfOfficeCracked = rules.Contains("block_if_office_cracked");
        _blockIfInstalledVersionGte = rules.Contains("block_if_installed_version_gte");
        _blockIfKeywordFile = rules.Contains("block_if_keyword_file");
        _requireInternet = rules.Contains("require_internet");
        _uninstall = existing.Uninstall;
        _dataEnabled = existing.Data is not null;
        _dataTargetDir = existing.Data?.TargetDir ?? "";
        _dataFilesText = string.Join("\n", existing.Data?.Files ?? new());
        _origType = existing.InstallerType; _origKind = existing.Kind;
        ExistingFiles.Add(new ExistingFileRow("Bộ cài", existing.InstallerFile, false, () => { PickInstaller(); return InstallerPath; },
            () => { InstallerPath = null; Type = _origType; Kind = _origKind; }));
        foreach (var x in existing.Extras ?? new()) ExistingFiles.Add(new ExistingFileRow("File đi kèm", x, true, _pickFile));
        foreach (var x in _existingDocs) ExistingFiles.Add(new ExistingFileRow("Tài liệu", x, true, _pickFile));
    }

    private ScriptBox Box(string title, string baseName, string? original, string? oldFile) =>
        new(title, baseName, _pickFile, e => Error = e, original, oldFile);

    private readonly bool _postIsMain;
    public ScriptBox PreScript { get; }
    public ScriptBox PostScript { get; }
    public ScriptBox UninstallScript { get; }
    public IReadOnlyList<ScriptBox> ScriptBoxes { get; }

    public ObservableCollection<ExistingFileRow> ExistingFiles { get; } = new();
    public ObservableCollection<string> ExtraFolders { get; } = new();

    public bool IsEdit { get; }
    public string Title => IsEdit ? "Sửa phần mềm" : "Thêm phần mềm";
    /// <summary>Stored files are kept as they are unless a row is set to Thay or Bỏ.</summary>
    public string? EditHint => IsEdit ? "Các file hiện có được giữ nguyên; chọn Thay hoặc Bỏ để đổi." : null;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(DataFolderHint), nameof(DataFolderText), nameof(DataPreview))]
    [NotifyCanExecuteChangedFor(nameof(PickDataFilesCommand), nameof(OpenDataFolderCommand))]
    private string _id = "";
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _description = "";
    [ObservableProperty] private string _version = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(InstallerFileName), nameof(InstallerSubtitle), nameof(TypeLabel), nameof(KeepOldEnabled), nameof(KeepOldHint))]
    private string? _installerPath;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(TypeLabel), nameof(IsMsi))]
    private InstallerType _type = InstallerType.Exe;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(KindText), nameof(KindWarning))]
    private InstallerKind _kind = InstallerKind.Unknown;
    [ObservableProperty] private string _silentArgs = "";
    [ObservableProperty] private string? _targetDir;
    [ObservableProperty] private string _timeoutText = "1800";
    // The name field takes plain text ("Notepad++"); the stored rule is a regex built from it. A hand-written regex
    // from an older vault is shown as is and kept while the field is left untouched.
    private readonly string? _loadedRegex;
    private readonly string _loadedText = "";
    static readonly Regex AutoPattern = new(@"^\(\?<!\[A-Za-z0-9\]\)(.+)\(\?!\[A-Za-z\]\)$");
    static string TextOf(string? regex) =>
        regex is null ? "" : AutoPattern.Match(regex) is { Success: true } m ? Regex.Unescape(m.Groups[1].Value) : regex;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(DisplayNameRegex))] private string _displayNameText = "";
    public string? DisplayNameRegex => DisplayNameText.Trim() is not { Length: > 0 } t ? null
        : DisplayNameText == _loadedText && _loadedRegex is not null ? _loadedRegex : UpdateImporter.AutoRegex(t);
    [ObservableProperty] private bool _keepOld;

    partial void OnInstallerPathChanged(string? value) { if (IsEdit && value is null) KeepOld = false; }
    /// <summary>Keeping the old version only makes sense next to a new installer.</summary>
    public bool KeepOldEnabled => !IsEdit || InstallerPath is not null;
    public string? KeepOldHint => KeepOldEnabled ? null : "Chọn file cài mới để giữ bản cũ";

    public string? InstallerFileName => InstallerPath is null ? _existing?.InstallerFile : Path.GetFileName(InstallerPath);
    public string InstallerSubtitle => InstallerPath is not null ? Path.GetDirectoryName(InstallerPath) ?? ""
        : _existing is not null ? "Đang dùng file cài trong kho — chọn file mới nếu muốn thay."
        : "File .msi, .exe hoặc .zip. Tên và phiên bản được điền sẵn nếu đọc được.";
    public string? TypeLabel => InstallerPath is null && !IsEdit ? null : Type.ToString().ToUpperInvariant();
    public string? KindText => Kind switch
    {
        InstallerKind.Msi => "Đã nhận diện: MSI",
        InstallerKind.Inno => "Đã nhận diện: Inno Setup",
        InstallerKind.Nsis => "Đã nhận diện: NSIS",
        InstallerKind.Burn => "Đã nhận diện: WiX Burn",
        InstallerKind.InstallShield => "Đã nhận diện: InstallShield",
        InstallerKind.Zip => "Đã nhận diện: Gói zip",
        InstallerKind.Script => "Đã nhận diện: Chỉ script",
        _ => null
    };
    public string? KindWarning => Kind == InstallerKind.Unknown && _pickedUnknown
        ? "Không nhận diện được loại bộ cài — hãy nhập tham số cài ngầm" : null;
    public bool IsMsi => Type == InstallerType.Msi;

    public ObservableCollection<string> ExtraFiles { get; } = new();
    public ObservableCollection<string> DocFiles { get; } = new();
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IconText))] private string? _iconPath;
    /// <summary>The current icon of the package being edited; written back unless the admin picks or drops it.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IconText))] private string? _keepIconPngB64;
    public string IconText => IconPath is not null ? Path.GetFileName(IconPath)
        : KeepIconPngB64 is not null ? "Giữ icon hiện tại" : "Mặc định";
    /// <summary>True when the text reads as PowerShell ($ variables or Verb-Noun cmdlets), so it is saved as .ps1 not .cmd.</summary>
    internal static bool LooksLikePowerShell(string s) =>
        Regex.IsMatch(s, @"\$\w") ||
        Regex.IsMatch(s, @"\b(Get|Set|New|Remove|Start|Stop|Add|Test|Out|Where|ForEach|Select|Invoke|Import|Export|Copy|Move|Write|Join|Split|Convert)-[A-Z]\w+") ||
        s.Contains("-ErrorAction", StringComparison.OrdinalIgnoreCase);

    /// <summary>Off: nothing is copied. On: the listed files of DuLieu\&lt;mã phần mềm&gt; go to DataTargetDir after a successful install.</summary>
    [ObservableProperty] private bool _dataEnabled;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DataPreview))] private string _dataTargetDir = "";
    /// <summary>One file per line: "tên trong DuLieu => tên khi chép" or just a name.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DataPreview))] private string _dataFilesText = "";

    private readonly string? _dataRoot;
    private readonly Func<string, string>? _dataDirFor;
    private readonly Action<string> _openFolder;
    /// <summary>DuLieu\&lt;id&gt; next to the exe; null without an id that is a plain folder name.</summary>
    string? DataDir => (_dataRoot is null && _dataDirFor is null) || Id.Trim() is not { Length: > 0 } id || Path.GetFileName(id) != id
        || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ? null : _dataDirFor?.Invoke(id) ?? Path.Combine(_dataRoot!, id);
    bool HasDataDir() => DataDir != null;
    string[] DataDirFiles() => DataDir is { } d && Directory.Exists(d)
        ? Directory.GetFiles(d).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray() : Array.Empty<string>();
    public string DataFolderText => DataDir is null ? "Điền mã phần mềm trước"
        : $"{Installer.Core.Install.DataCopier.FolderName}\\{Id.Trim()} · " + (DataDirFiles() is { Length: > 0 } f ? $"{f.Length} file" : "chưa có file");

    /// <summary>The exact name each line writes, shown for the first unit file in the folder.</summary>
    public string? DataPreview
    {
        get
        {
            var lines = DataFilesText.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            if (lines.Count == 0 || string.IsNullOrWhiteSpace(DataTargetDir)) return null;
            var files = DataDirFiles().Select(f => Path.GetFileName(f)!).ToList();
            var sample = files.FirstOrDefault();
            var unit = sample is null ? null : Path.GetFileNameWithoutExtension(sample);
            var outLines = new List<string>();
            foreach (var line in lines)
            {
                if (line == Installer.Core.Install.DataCopier.All)
                {
                    outLines.Add(files.Count == 0 ? "* (chưa có file trong DuLieu)"
                        : $"Tất cả {files.Count} file, giữ nguyên tên → {DataTargetDir.Trim()}");
                    continue;
                }
                var i = line.IndexOf("=>", StringComparison.Ordinal);
                var from = i < 0 ? "{DonVi}" : line[..i].Trim();   // a bare line is the name after copying the unit's file
                var to = (i < 0 ? line : line[(i + 2)..]).Trim();
                var ext = Path.GetExtension(to);
                var src = from.Contains("{DonVi}", StringComparison.OrdinalIgnoreCase)
                    ? (unit is null ? "(chưa có file trong DuLieu)"
                        : files.FirstOrDefault(f => string.Equals(f, unit + ext, StringComparison.OrdinalIgnoreCase)) ?? sample!)
                    : files.Contains(from, StringComparer.OrdinalIgnoreCase) ? from : from + " (chưa có trong DuLieu)";
                outLines.Add($"{src} → {Path.Combine(DataTargetDir.Trim(), to.Replace("{DonVi}", unit ?? "{DonVi}", StringComparison.OrdinalIgnoreCase))}");
            }
            return (unit is null ? "Xem trước (ghi đè nếu đã có):" : $"Xem trước với đơn vị {unit} (ghi đè nếu đã có):") + "\n" + string.Join("\n", outLines);
        }
    }

    /// <summary>Copies the picked files into DuLieu\&lt;id&gt; (created when missing); a same-named file is always overwritten.</summary>
    [RelayCommand(CanExecute = nameof(HasDataDir))]
    private void PickDataFiles()
    {
        var picked = _pickFiles();
        if (picked.Count == 0 || DataDir is not { } dir) return;
        try
        {
            Directory.CreateDirectory(dir);
            foreach (var f in picked)
            {
                var dest = Path.Combine(dir, Path.GetFileName(f));
                if (File.Exists(dest)) File.SetAttributes(dest, File.GetAttributes(dest) & ~FileAttributes.ReadOnly);
                File.Copy(f, dest, overwrite: true);
            }
            Error = null;
        }
        catch (Exception ex) { Error = "Không chép được file vào " + dir + ": " + Installer.Core.Errors.ErrorText.ForUser(ex); }
        OnPropertyChanged(nameof(DataFolderText)); OnPropertyChanged(nameof(DataPreview));
    }

    [RelayCommand(CanExecute = nameof(HasDataDir))]
    private void OpenDataFolder()
    {
        if (DataDir is not { } dir) return;
        try { Directory.CreateDirectory(dir); _openFolder(dir); }
        catch (Exception ex) { Error = Installer.Core.Errors.ErrorText.ForUser(ex); }
        OnPropertyChanged(nameof(DataFolderText));
    }
    public string DataFolderHint => $"Thư mục phần mềm tạo ra sau khi cài. File lấy từ DuLieu\\{(string.IsNullOrWhiteSpace(Id) ? "<mã phần mềm>" : Id.Trim())} bên cạnh SecureInstaller.exe (không mã hóa).";
    [ObservableProperty] private string _scriptTimeoutText = "300";
    /// <summary>Where this package goes when several are installed in one run.</summary>
    [ObservableProperty] private InstallOrder _installOrder = InstallOrder.Normal;
    public IReadOnlyList<InstallOrderOption> InstallOrders { get; } =
        new[] { InstallOrder.First, InstallOrder.Normal, InstallOrder.Last }.Select(o => new InstallOrderOption(o, InstallQueue.Label(o))).ToList();

    /// <summary>"Nguồn cập nhật": manual / external / pinned from the combo; a winget:/url: source is kept and shown read-only.</summary>
    [ObservableProperty] private string _updateSource = UpdateSources.Manual;
    public IReadOnlyList<UpdateSourceOption> UpdateSourceOptions { get; } = new UpdateSourceOption[]
    {
        new(UpdateSources.Manual, "Tải tay"), new(UpdateSources.External, "Do hệ thống khác cập nhật"), new(UpdateSources.Pinned, "Không cập nhật"),
    };
    private readonly string? _fixedSource;
    public bool IsFixedSource => _fixedSource is not null;
    public string? FixedSourceText => UpdateSources.KindOf(_fixedSource) switch
    {
        UpdateSourceKind.Winget => "Danh mục winget: " + _fixedSource!["winget:".Length..],
        UpdateSourceKind.Url => "Link hãng: " + _fixedSource!["url:".Length..],
        _ => null,
    };
    /// <summary>"Hãng ký số: …" with "Đổi hãng ký…" (an admin editing a stored package). The delegate shows the dialog and gives
    /// the save to run, or null when cancelled.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SignerText))] private string? _signer;
    public string SignerText => "Hãng ký số: " + (Signer ?? Strings.ImportUnverified);
    public bool CanChangeSigner => _changeSigner is not null && _existing is not null;

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task ChangeSigner()
    {
        if (!CanChangeSigner) return;
        Error = null;
        if (_changeSigner!(_existing!) is not { } save) return;
        IsBusy = true;   // no Lưu while the signer is being saved: it would write the old one back
        try { var s = await save(); _existing = _existing! with { Signer = s }; Signer = s; }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); }
        finally { IsBusy = false; }
    }

    internal const string BadUninstallBelow = "Phiên bản ở ô gỡ bản cũ chỉ được chứa chữ không dấu, số, dấu chấm, gạch ngang hoặc gạch dưới";
    /// <summary>"Gỡ bản cũ khi máy có bản thấp hơn": the version box counts only while the switch is on.</summary>
    [ObservableProperty] private bool _uninstallBelowOn;
    [ObservableProperty] private string _uninstallBelowText = "";

    [ObservableProperty] private bool _blockIfWindowsCracked;
    [ObservableProperty] private bool _blockIfOfficeCracked;
    [ObservableProperty] private bool _blockIfInstalledVersionGte;
    [ObservableProperty] private bool _blockIfKeywordFile;
    [ObservableProperty] private bool _requireInternet;

    [ObservableProperty] private string? _error;

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(CancelCommand), nameof(ChangeSignerCommand))]
    [NotifyPropertyChangedFor(nameof(BusyMessage), nameof(IsIdle))]
    private bool _isBusy;
    public bool IsIdle => !IsBusy;
    public string? BusyMessage => IsBusy ? AdminViewModel.BusyText : null;

    [RelayCommand]
    private void PickInstaller()
    {
        var path = _pickFile();
        if (string.IsNullOrEmpty(path)) return;
        InstallerPath = path;
        if (Installer.Core.Install.ScriptRunner.Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
        {
            // A script is the whole package: it runs as is, with no silent switches and no installer metadata to read.
            Type = InstallerType.Script; Kind = InstallerKind.Script; SilentArgs = ""; _pickedUnknown = false;
            OnPropertyChanged(nameof(KindWarning));
            if (string.IsNullOrWhiteSpace(Id) && !string.IsNullOrWhiteSpace(Name)) Id = UpdateImporter.Slug(Name);
            return;
        }
        Type = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".msi" => InstallerType.Msi,
            ".zip" => InstallerType.Zip,
            _ => InstallerType.Exe
        };
        var previousDefault = InstallerKindDetector.SilentArgsFor(Kind);
        var kind = _detectKind(path);
        _pickedUnknown = kind == InstallerKind.Unknown;
        Kind = kind;
        OnPropertyChanged(nameof(KindWarning));
        if (string.IsNullOrWhiteSpace(SilentArgs) || SilentArgs == previousDefault)
            SilentArgs = InstallerKindDetector.SilentArgsFor(kind);
        var (name, version, code) = _readInfo(path);
        if (string.IsNullOrWhiteSpace(Name) && name is not null) Name = name;
        // File versions like "10.0.1 (build 5)" would fail the vault's version rule, so only the numeric part is used.
        if (string.IsNullOrWhiteSpace(Version) && version is not null) Version = LeadingVersion.Match(version).Value;
        if (string.IsNullOrWhiteSpace(Id) && !string.IsNullOrWhiteSpace(Name)) Id = UpdateImporter.Slug(Name);
        if (Type == InstallerType.Msi && string.IsNullOrWhiteSpace(_productCode) && code is not null) _productCode = code;
        if (Type == InstallerType.Exe && string.IsNullOrWhiteSpace(DisplayNameText) && name is not null
            && TrailingVersion.Replace(name.Trim(), "") is { Length: > 0 } baseName)
            DisplayNameText = baseName;
    }

    private static void AddDistinct(ObservableCollection<string> list, IEnumerable<string> files)
    {
        foreach (var f in files)
            if (!list.Contains(f, StringComparer.OrdinalIgnoreCase)) list.Add(f);
    }

    [RelayCommand] private void AddExtraFiles() => AddDistinct(ExtraFiles, _pickFiles());
    [RelayCommand] private void RemoveExtraFile(string? f) { if (f != null) ExtraFiles.Remove(f); }
    [RelayCommand]
    private void AddExtraFolder()
    {
        if (_pickFolder?.Invoke() is { Length: > 0 } p && !ExtraFolders.Contains(p, StringComparer.OrdinalIgnoreCase)) ExtraFolders.Add(p);
    }
    [RelayCommand] private void RemoveExtraFolder(string? f) { if (f != null) ExtraFolders.Remove(f); }
    [RelayCommand] private void AddDocs() => AddDistinct(DocFiles, _pickFiles());
    [RelayCommand] private void RemoveDoc(string? f) { if (f != null) DocFiles.Remove(f); }
    [RelayCommand] private void PickIcon() { if (_pickFile() is { Length: > 0 } p) IconPath = p; }
    [RelayCommand] private void ClearIcon() { IconPath = null; KeepIconPngB64 = null; }

    private static string? Opt(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static bool TryParseSeconds(string? text, out int sec) =>
        int.TryParse(text?.Trim(), out sec) && sec is >= 1 and <= 86400;

    internal const string NoInstaller = "Chọn file cài, hoặc viết một script (trước hoặc sau cài) để làm gói chỉ có script";

    /// <summary>Returns the first validation error, or builds the draft.</summary>
    private string? Validate(out PackageDraft? draft)
    {
        draft = null;
        if (string.IsNullOrWhiteSpace(Name)) return "Nhập tên phần mềm";
        if (!SafeId.IsMatch(Id?.Trim() ?? "")) return "Mã phần mềm chỉ được chứa chữ không dấu, số, dấu chấm, gạch ngang hoặc gạch dưới";
        if (string.IsNullOrWhiteSpace(Version)) return "Nhập phiên bản";
        if (!SafeVersion.IsMatch(Version.Trim())) return "Phiên bản chỉ được chứa chữ không dấu, số, dấu chấm, gạch ngang hoặc gạch dưới";
        if (UninstallBelowOn && UninstallBelowText.Trim() is { Length: > 0 } below && !SafeVersion.IsMatch(below)) return BadUninstallBelow;
        if (!TryParseSeconds(TimeoutText, out var timeout)) return "Thời gian chờ phải từ 1 đến 86400 giây";
        var instPath = InstallerPath; var type = Type; var kind = Kind;
        var scriptTimeout = 0;
        var (pre, keptPre) = PreScript.Resolve();
        var (post, keptPost) = PostScript.Resolve();
        var (uninst, keptUninst) = UninstallScript.Resolve();
        bool Gone(ScriptBox b, string? n, string? k) => n is not null || (b.OldFile is not null && k is null);
        var scriptsChanged = Gone(PreScript, pre, keptPre) || Gone(PostScript, post, keptPost) || Gone(UninstallScript, uninst, keptUninst);
        if (_postIsMain)
        {
            // The slot holds the main script of a Script package: a new content replaces it, an empty slot is not allowed.
            if (instPath is null && post is not null) { instPath = post; type = InstallerType.Script; kind = InstallerKind.Script; }
            else if (instPath is null && keptPost is null) return NoInstaller;
            post = keptPost = null;
        }
        if (string.IsNullOrEmpty(instPath) && !IsEdit)
        {
            // No installer: exactly one pre/post script becomes the whole package (a script package).
            if ((pre is null) == (post is null)) return NoInstaller;
            instPath = pre ?? post; pre = post = null; type = InstallerType.Script; kind = InstallerKind.Script;
        }
        if ((pre ?? post ?? uninst ?? keptPre ?? keptPost ?? keptUninst) is not null && !TryParseSeconds(ScriptTimeoutText, out scriptTimeout))
            return "Thời gian chờ của script phải từ 1 đến 86400 giây";

        var rules = new (bool On, string Type)[]
        {
            (BlockIfWindowsCracked, "block_if_windows_cracked"), (BlockIfOfficeCracked, "block_if_office_cracked"),
            (BlockIfInstalledVersionGte, "block_if_installed_version_gte"), (BlockIfKeywordFile, "block_if_keyword_file"),
            (RequireInternet, "require_internet"),
        }.Where(r => r.On).Select(r => new RuleSpec(r.Type)).ToList();
        List<ExistingFileRow> Rows(string kind) => ExistingFiles.Where(r => r.Kind == kind).ToList();
        var extras = ExtraFiles.Concat(Rows("File đi kèm").Where(r => r.IsReplace).Select(r => r.Replacement!)).ToList();
        var docs = DocFiles.Concat(Rows("Tài liệu").Where(r => r.IsReplace).Select(r => r.Replacement!)).ToList();
        List<ExtraFile>? entries = null;
        try { if (ExtraFolders.Count > 0) entries = ExtraFolders.SelectMany(PackageSource.ReadFolder).ToList(); }
        catch (InvalidDataException ex) { return ex.Message; }
        PackageEdit? edit = null;
        if (_existing is not null)
        {
            var kept = new KeptFiles(instPath is null ? _existing.InstallerFile : null,
                _existing.Extras is null ? null : Rows("File đi kèm").Where(r => r.IsKeep).Select(r => r.Name).ToList(),
                Rows("Tài liệu").Where(r => r.IsKeep).Select(r => r.Name).ToList(), keptPre, keptPost, keptUninst);
            var changed = instPath is not null || IconPath is not null || extras.Count > 0 || docs.Count > 0 || entries is not null
                || scriptsChanged || ExistingFiles.Any(r => !r.IsKeep);
            edit = new PackageEdit(_existing, kept, changed);
        }
        DataCopy? data = null;
        if (DataEnabled)
        {
            data = new DataCopy(DataTargetDir.Trim(), DataFilesText.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList());
            if (Installer.Core.Install.DataCopier.Validate(data) is { } dataErr) return dataErr;
        }
        draft = new PackageDraft(Id!.Trim(), Name.Trim(), Version.Trim(), type, instPath, type == InstallerType.Script ? "" : SilentArgs?.Trim() ?? "",
            Opt(TargetDir), timeout, new DetectRule(Opt(_productCode), Opt(DisplayNameRegex)), extras,
            docs, IconPath, pre, post, scriptTimeout, rules, _uninstall,
            _postActions.ToList(), IconPath is null ? KeepIconPngB64 : null, kind, uninst, entries, edit, data, InstallOrder,
            UpdateSource: _fixedSource ?? UpdateSource ?? UpdateSources.Manual, UninstallBelow: UninstallBelowOn ? UninstallBelowText.Trim() : "", Description: Description.Trim());
        return null;
    }

    private bool NotBusy() => !IsBusy;

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task Save()
    {
        Error = Validate(out var draft);
        if (draft is null) return;
        IsBusy = true;
        try { await _save(draft); }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private void Cancel() => _onCancel();
}
