using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core.Errors;
using Installer.Core.Model;
using Installer.Core.Platform;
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

/// <summary>Add/edit form for one package; produces a <see cref="PackageDraft"/> so admins never hand-write manifest.json.</summary>
public partial class PackageEditorViewModel : ObservableObject
{
    static readonly Regex SafeId = new(@"^[A-Za-z0-9._-]+\z");
    static readonly Regex SlugBad = new(@"[^a-z0-9._-]+");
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
    private readonly PackageEntry? _existing;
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
        Func<string?>? pickFolder = null)
    {
        _pickFolder = pickFolder;
        _pickFile = pickFile; _pickFiles = pickFiles; _save = save; _onCancel = onCancel;
        _readInfo = readInfo ?? (p => Installer.Core.Platform.InstallerInfoReader.Read(p));
        _detectKind = detectKind ?? InstallerKindDetector.Detect;
        if (existing is null) return;

        IsEdit = true;
        _existing = existing;
        _postActions = existing.PostActions?.ToList() ?? new();
        _existingDocs = existing.Docs?.ToList() ?? new();
        _keepIconPngB64 = existing.IconPngB64;
        _id = existing.Id; _name = existing.Name; _version = existing.Version; _type = existing.InstallerType; _kind = existing.Kind;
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
        ExistingFileRow? Script(string kind, string? name) => name is null ? null : AddRow(new ExistingFileRow(kind, name, true, _pickFile));
        _preRow = Script("Script trước cài", existing.PreScript);
        _postRow = Script("Script sau cài", existing.PostScript);
        _uninstRow = Script("Script gỡ", existing.UninstallScript);
    }

    private ExistingFileRow AddRow(ExistingFileRow r) { ExistingFiles.Add(r); return r; }

    public ObservableCollection<ExistingFileRow> ExistingFiles { get; } = new();
    public ObservableCollection<string> ExtraFolders { get; } = new();

    public bool IsEdit { get; }
    public string Title => IsEdit ? "Sửa phần mềm" : "Thêm phần mềm";
    /// <summary>Stored files are kept as they are unless a row is set to Thay or Bỏ.</summary>
    public string? EditHint => IsEdit ? "Các file hiện có được giữ nguyên; chọn Thay hoặc Bỏ để đổi." : null;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(DataFolderHint))] private string _id = "";
    [ObservableProperty] private string _name = "";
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
    static string AutoRegex(string name) => "(?<![A-Za-z0-9])" + Regex.Escape(name) + "(?![A-Za-z])";
    static string TextOf(string? regex) =>
        regex is null ? "" : AutoPattern.Match(regex) is { Success: true } m ? Regex.Unescape(m.Groups[1].Value) : regex;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(DisplayNameRegex))] private string _displayNameText = "";
    public string? DisplayNameRegex => DisplayNameText.Trim() is not { Length: > 0 } t ? null
        : DisplayNameText == _loadedText && _loadedRegex is not null ? _loadedRegex : AutoRegex(t);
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
    [ObservableProperty] private string? _preScriptPath;
    [ObservableProperty] private string? _postScriptPath;
    [ObservableProperty] private string? _uninstallScriptPath;
    // Typed script content; when non-empty it is saved as the script instead of a picked file.
    [ObservableProperty] private string _preScriptText = "";
    [ObservableProperty] private string _postScriptText = "";
    [ObservableProperty] private string _uninstallScriptText = "";

    /// <summary>True when the text reads as PowerShell ($ variables or Verb-Noun cmdlets), so it is saved as .ps1 not .cmd.</summary>
    internal static bool LooksLikePowerShell(string s) =>
        Regex.IsMatch(s, @"\$\w") ||
        Regex.IsMatch(s, @"\b(Get|Set|New|Remove|Start|Stop|Add|Test|Out|Where|ForEach|Select|Invoke|Import|Export|Copy|Move|Write|Join|Split|Convert)-[A-Z]\w+") ||
        s.Contains("-ErrorAction", StringComparison.OrdinalIgnoreCase);

    static string? ScriptFromText(string text, string baseName)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var dir = Path.Combine(Path.GetTempPath(), "SI_script_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, baseName + (LooksLikePowerShell(text) ? ".ps1" : ".cmd"));
        File.WriteAllText(path, text);   // WPF multiline text already uses CRLF
        return path;
    }
    /// <summary>Off: nothing is copied. On: the listed files of DuLieu\&lt;mã phần mềm&gt; go to DataTargetDir after a successful install.</summary>
    [ObservableProperty] private bool _dataEnabled;
    [ObservableProperty] private string _dataTargetDir = "";
    /// <summary>One file per line: "tên trong DuLieu => tên khi chép" or just a name.</summary>
    [ObservableProperty] private string _dataFilesText = "";
    public string DataFolderHint => $"Thư mục phần mềm tạo ra sau khi cài. File lấy từ DuLieu\\{(string.IsNullOrWhiteSpace(Id) ? "<mã phần mềm>" : Id.Trim())} bên cạnh SecureInstaller.exe (không mã hóa).";
    [ObservableProperty] private string _scriptTimeoutText = "300";

    [ObservableProperty] private bool _blockIfWindowsCracked;
    [ObservableProperty] private bool _blockIfOfficeCracked;
    [ObservableProperty] private bool _blockIfInstalledVersionGte;
    [ObservableProperty] private bool _blockIfKeywordFile;
    [ObservableProperty] private bool _requireInternet;

    [ObservableProperty] private string? _error;

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(CancelCommand))]
    [NotifyPropertyChangedFor(nameof(BusyMessage), nameof(IsIdle))]
    private bool _isBusy;
    public bool IsIdle => !IsBusy;
    public string? BusyMessage => IsBusy ? AdminViewModel.BusyText : null;

    /// <summary>"Công cụ Đồ họa" → "cong-cu-do-hoa": strip Vietnamese marks, then keep only id-safe characters.</summary>
    internal static string Slug(string name)
    {
        var sb = new StringBuilder();
        foreach (var c in name.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(c is 'đ' or 'Đ' ? 'd' : c);
        return SlugBad.Replace(sb.ToString().ToLowerInvariant(), "-").Trim('-');
    }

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
            if (string.IsNullOrWhiteSpace(Id) && !string.IsNullOrWhiteSpace(Name)) Id = Slug(Name);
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
        if (string.IsNullOrWhiteSpace(Id) && !string.IsNullOrWhiteSpace(Name)) Id = Slug(Name);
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
    [RelayCommand] private void PickPreScript() { if (_pickFile() is { Length: > 0 } p) PreScriptPath = p; }
    [RelayCommand] private void ClearPreScript() => PreScriptPath = null;
    [RelayCommand] private void PickPostScript() { if (_pickFile() is { Length: > 0 } p) PostScriptPath = p; }
    [RelayCommand] private void ClearPostScript() => PostScriptPath = null;
    [RelayCommand] private void PickUninstallScript() { if (_pickFile() is { Length: > 0 } p) UninstallScriptPath = p; }
    [RelayCommand] private void ClearUninstallScript() => UninstallScriptPath = null;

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
        if (!TryParseSeconds(TimeoutText, out var timeout)) return "Thời gian chờ phải từ 1 đến 86400 giây";
        var instPath = InstallerPath; var type = Type; var kind = Kind;
        var scriptTimeout = 0;
        // A picked script wins over the stored one; otherwise the row decides (kept name, replacement, or removed).
        string? Pick(string? picked, ExistingFileRow? row) => picked ?? (row?.IsReplace == true ? row.Replacement : null);
        string? Kept(string? picked, ExistingFileRow? row) => picked is null && row?.IsKeep == true ? row.Name : null;
        // Typed content wins over a picked file.
        var pre = ScriptFromText(PreScriptText, "truoc-cai") ?? Pick(PreScriptPath, _preRow);
        var post = ScriptFromText(PostScriptText, "sau-cai") ?? Pick(PostScriptPath, _postRow);
        var uninst = ScriptFromText(UninstallScriptText, "go-cai") ?? Pick(UninstallScriptPath, _uninstRow);
        var keptPre = Kept(PreScriptPath, _preRow); var keptPost = Kept(PostScriptPath, _postRow); var keptUninst = Kept(UninstallScriptPath, _uninstRow);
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
            var kept = new KeptFiles(InstallerPath is null ? _existing.InstallerFile : null,
                _existing.Extras is null ? null : Rows("File đi kèm").Where(r => r.IsKeep).Select(r => r.Name).ToList(),
                Rows("Tài liệu").Where(r => r.IsKeep).Select(r => r.Name).ToList(), keptPre, keptPost, keptUninst);
            var changed = InstallerPath is not null || IconPath is not null || extras.Count > 0 || docs.Count > 0 || entries is not null
                || (pre ?? post ?? uninst) is not null || ExistingFiles.Any(r => !r.IsKeep);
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
            _postActions.ToList(), IconPath is null ? KeepIconPngB64 : null, kind, uninst, entries, edit, data);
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
