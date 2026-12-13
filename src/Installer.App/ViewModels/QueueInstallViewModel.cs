using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core.Errors;
using Installer.Core.Install;
using Installer.Core.Model;

namespace Installer.App.ViewModels;

/// <summary>One package in an install/uninstall queue. A class rather than a record: records cannot derive from ObservableObject.</summary>
public partial class QueueItem : ObservableObject
{
    public const string Waiting = "Đang chờ";
    public const string Succeeded = "Thành công";
    public const string Reboot = "Cần khởi động lại";
    public const string Failed = "Lỗi";
    public const string Cancelled = "Đã hủy";
    public const string Skipped = "Đã bỏ qua";

    public QueueItem(PackageEntry package)
    {
        Package = package;
        Icon = PackageRowViewModel.DecodeIcon(package.IconPngB64);
    }

    public PackageEntry Package { get; }
    /// <summary>Position in the queue, renumbered when a waiting item is removed.</summary>
    [ObservableProperty] private int _stt;
    public string Name => Package.Name;
    public string Version => Package.Version;
    public byte[]? Icon { get; }

    [ObservableProperty] private string _status = Waiting;
    [ObservableProperty] private string? _message;
    /// <summary>Drives the row colour in the view: "ok", "warn", "error", "muted", "active" or "waiting".</summary>
    [ObservableProperty] private string _tone = "waiting";

    /// <summary>How to fix a failure (null when nothing to fix); "Xem cách khắc phục" reopens it.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasHelp)), NotifyPropertyChangedFor(nameof(PillText))] private ErrorHelp? _help;
    public bool HasHelp => Help != null;
    /// <summary>The status pill: a failure shows its plain label ("✕ File đang mở").</summary>
    public string PillText => Help is { } h ? "✕ " + h.Label : Status;
    partial void OnStatusChanged(string value) => OnPropertyChanged(nameof(PillText));
    /// <summary>Everything known about the failure, for "Chép chi tiết lỗi".</summary>
    public string? Detail { get; set; }
}

/// <summary>Runs packages one after another (install or uninstall); a failed item never stops the queue.</summary>
public partial class QueueInstallViewModel : ObservableObject
{
    public const string RebootLine = "Hãy khởi động lại máy để hoàn tất.";
    public const string UninstallRunningText = "Đang gỡ";
    public const string CancellingText = "Đang hủy…";
    public const string TimeoutText = "Đã hết thời gian chờ";

    private readonly CancellationTokenSource _cts = new();
    private readonly Action _onBack;

    public QueueInstallViewModel(string title, IReadOnlyList<PackageEntry> items,
        Func<PackageEntry, IProgress<InstallProgress>, CancellationToken, Task<InstallOutcome>> run, Action onBack,
        string runningText = "Đang cài")
        : this(title, items, run, onBack, a => new Progress<InstallProgress>(a), runningText) { }

    /// <summary>Tests pass a synchronous progress factory so they don't depend on a SynchronizationContext.</summary>
    internal QueueInstallViewModel(string title, IReadOnlyList<PackageEntry> items,
        Func<PackageEntry, IProgress<InstallProgress>, CancellationToken, Task<InstallOutcome>> run, Action onBack,
        Func<Action<InstallProgress>, IProgress<InstallProgress>> progressFactory, string runningText = "Đang cài")
    {
        Title = title;
        RunningText = runningText;
        _onBack = onBack;
        foreach (var p in items) Items.Add(new QueueItem(p) { Stt = Items.Count + 1 });
        Header = $"Phần mềm {Math.Min(1, Items.Count)}/{Items.Count}";
        Step = "Đang chuẩn bị";
        _ui = SynchronizationContext.Current;
        Completion = RunAsync(run, progressFactory);
    }

    private readonly SynchronizationContext? _ui;
    private bool _waitingForNetwork;
    private string _stepText = "";

    /// <summary>A download is retrying after a failure: the step reads "Chờ mạng…" until bytes move again, then goes back to the real
    /// step. Callable from any thread.</summary>
    public void SetWaiting(bool waiting)
    {
        void Apply()
        {
            if (_waitingForNetwork == waiting) return;
            _waitingForNetwork = waiting;
            if (Running()) Step = waiting ? Core.Strings.WaitingForNetwork : _stepText;
        }
        if (_ui is null || SynchronizationContext.Current == _ui) Apply(); else _ui.Post(_ => Apply(), null);
    }

    public string Title { get; }
    public string RunningText { get; }
    public bool IsUninstall => RunningText == UninstallRunningText;
    public ObservableCollection<QueueItem> Items { get; } = new();

    /// <summary>Completes when every item has finished or been skipped (never faults).</summary>
    public Task Completion { get; }

    [ObservableProperty] private string _header = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsIndeterminate))] private int? _percent;
    [ObservableProperty] private string _step = "";
    [ObservableProperty] private string _result = "";
    [ObservableProperty] private QueueItem? _currentItem;
    [ObservableProperty] private bool _hasProblems;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(CancelCommand)), NotifyCanExecuteChangedFor(nameof(BackCommand))]
    private bool _isDone;

    public bool IsIndeterminate => Percent is null;

    // ---------- While it runs: add, remove, minimise ----------
    private int _index;
    /// <summary>Set by the main list for an install queue: lets the user pick more packages (null = not offered).</summary>
    public Func<IReadOnlyList<PackageEntry>>? PickMore { get; set; }
    /// <summary>Set by the main list: shows the small corner card and goes back to the main screen.</summary>
    public Action? OnMinimize { get; set; }
    /// <summary>True while the queue runs (or waits to be closed) behind the corner card.</summary>
    [ObservableProperty] private bool _isMinimized;
    public bool CanAddMore => PickMore != null;
    public bool CanMinimizeQueue => OnMinimize != null;
    public bool MinimizeHintVisible => CanMinimizeQueue && !IsDone;
    /// <summary>Set by the main list: shows a modal dialog (the fix-help box pauses the queue until closed).</summary>
    public Func<object, bool>? ShowDialog { get; set; }

    /// <summary>"Xem cách khắc phục" on a failed row.</summary>
    [RelayCommand]
    private void ShowHelp(QueueItem? item)
    {
        if (item?.Help != null) ShowDialog?.Invoke(new FixHelpViewModel(this, item, null));
    }

    private void UpdateHeader() => Header = $"Phần mềm {Math.Min(_index + 1, Items.Count)}/{Items.Count}";
    private bool Running() => !IsDone && !_cts.IsCancellationRequested;

    [RelayCommand(CanExecute = nameof(Running))]
    private void AddMore()
    {
        if (PickMore is null || !Running()) return;
        foreach (var p in PickMore()) Append(p);
    }

    /// <summary>Adds a package at the end unless it is already waiting (a driver's scan app is chained this way). UI thread.</summary>
    public void Append(PackageEntry p)
    {
        if (IsDone || Items.Any(i => i.Status == QueueItem.Waiting && i.Package.Id == p.Id && i.Package.Version == p.Version)) return;
        Items.Add(new QueueItem(p) { Stt = Items.Count + 1 });
        UpdateHeader();
    }

    /// <summary>The ✕ of a waiting item: drops it before its turn.</summary>
    [RelayCommand]
    private void Remove(QueueItem? item)
    {
        if (item is null || IsDone || item.Status != QueueItem.Waiting || item == CurrentItem) return;
        Items.Remove(item);
        for (int i = 0; i < Items.Count; i++) Items[i].Stt = i + 1;
        UpdateHeader();
    }

    [RelayCommand(CanExecute = nameof(Running))]
    private void Minimize()
    {
        if (OnMinimize is null) return;
        IsMinimized = true;
        OnMinimize();
    }

    /// <summary>One line for the corner card.</summary>
    public string MiniText => IsDone
        ? $"Đã xong {Items.Count(x => x.Status is QueueItem.Succeeded or QueueItem.Reboot)}/{Items.Count}"
            + (Items.Count(x => x.Status == QueueItem.Failed) is var f and > 0 ? $" · {f} lỗi" : "")
        : $"{RunningText} {Math.Min(_index + 1, Items.Count)}/{Items.Count}: {CurrentItem?.Name} {CurrentItem?.Version}";
    /// <summary>The screen title: "Đang cài phần mềm 2/5", then "Cài đặt: Hoàn tất".</summary>
    public string TitleLine => IsDone ? $"{Title}: {Step}" : $"{RunningText} phần mềm {Math.Min(_index + 1, Items.Count)}/{Items.Count}";
    partial void OnHeaderChanged(string value) { OnPropertyChanged(nameof(MiniText)); OnPropertyChanged(nameof(TitleLine)); }
    partial void OnIsDoneChanged(bool value) { OnPropertyChanged(nameof(MiniText)); OnPropertyChanged(nameof(TitleLine)); OnPropertyChanged(nameof(MinimizeHintVisible)); AddMoreCommand.NotifyCanExecuteChanged(); MinimizeCommand.NotifyCanExecuteChanged(); }
    partial void OnCurrentItemChanged(QueueItem? value) => OnPropertyChanged(nameof(MiniText));

    private async Task RunAsync(Func<PackageEntry, IProgress<InstallProgress>, CancellationToken, Task<InstallOutcome>> run,
        Func<Action<InstallProgress>, IProgress<InstallProgress>> progressFactory)
    {
        var anyReboot = false;
        for (var i = 0; i < Items.Count; i++)
        {
            var item = Items[i];
            if (_cts.IsCancellationRequested)
            {
                Set(item, QueueItem.Skipped, "muted");
                continue;
            }

            _index = i;
            CurrentItem = item;
            UpdateHeader();
            Percent = null;
            Step = _stepText = "Đang chuẩn bị";
            _waitingForNetwork = false;
            Set(item, RunningText, "active");

            InstallOutcome outcome;
            var active = true;
            try
            {
                // After Cancel the step keeps showing "Đang hủy…" until the item actually stops.
                var progress = progressFactory(p =>
                {
                    if (active && !IsDone && !_cts.IsCancellationRequested) { Percent = p.Percent; _stepText = p.Step; Step = _waitingForNetwork ? Core.Strings.WaitingForNetwork : p.Step; }
                });
                outcome = await run(item.Package, progress, _cts.Token);
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested)
            {
                outcome = new(InstallStatus.Failed, null, ErrorText.Cancelled);
            }
            catch (OperationCanceledException)
            {
                // Cancelled without the user pressing Hủy (e.g. an internal timeout): a failure, not a cancel.
                outcome = new(InstallStatus.Failed, null, TimeoutText);
            }
            catch (Exception ex) { outcome = new(InstallStatus.Failed, null, ErrorText.ForUser(ex)); }
            active = false;

            switch (outcome.Status)
            {
                case InstallStatus.Success:
                    Set(item, QueueItem.Succeeded, "ok");
                    break;
                case InstallStatus.RebootRequired:
                    anyReboot = true;
                    Set(item, QueueItem.Reboot, "warn");
                    break;
                default:
                    // An item that did not finish while Cancel was pressed was stopped by it.
                    if (_cts.IsCancellationRequested) Set(item, QueueItem.Cancelled, "muted");
                    else
                    {
                        Set(item, QueueItem.Failed, "error");
                        item.Detail = outcome.Message + (outcome.ExitCode is { } c ? $"\nMã thoát: {c}" : "") + (outcome.Detail is { } d ? "\n" + d : "");
                        item.Help = ErrorHelp.For(outcome, item.Name, IsUninstall);
                        item.Message = item.Help?.Explain ?? outcome.Message; // the plain words, not "cannot read/write"
                        if (item.Help != null && ShowDialog != null)
                        {
                            // minimised or not, the box opens over the current screen (never switches screen) and the queue waits for it
                            var left = Items.Skip(i + 1).Count(x => x.Status == QueueItem.Waiting);
                            ShowDialog(new FixHelpViewModel(this, item, left));
                        }
                    }
                    break;
            }
        }

        CurrentItem = null;
        var ok = Items.Count(x => x.Status is QueueItem.Succeeded or QueueItem.Reboot);
        HasProblems = ok < Items.Count;
        Percent = 100; // never leave an indeterminate bar spinning on the result screen
        Step = _cts.IsCancellationRequested ? "Đã dừng" : "Hoàn tất";
        Result = $"{ok}/{Items.Count} phần mềm thành công." + (anyReboot ? "\n" + RebootLine : "");
        IsDone = true;
        _cts.Dispose(); // IsCancellationRequested stays readable after Dispose; Cancel is a no-op once done
    }

    private static void Set(QueueItem item, string status, string tone)
    {
        item.Status = status;
        item.Tone = tone;
    }

    private bool CanCancel() => !IsDone && !_cts.IsCancellationRequested;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        if (IsDone || _cts.IsCancellationRequested) return;
        _cts.Cancel();
        Step = CancellingText;
        CancelCommand.NotifyCanExecuteChanged();
        AddMoreCommand.NotifyCanExecuteChanged();
        MinimizeCommand.NotifyCanExecuteChanged();
    }

    private bool CanBack() => IsDone;

    [RelayCommand(CanExecute = nameof(CanBack))]
    private void Back() => _onBack();
}
