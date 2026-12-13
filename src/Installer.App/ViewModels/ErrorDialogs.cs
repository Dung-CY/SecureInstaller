using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core.Errors;

namespace Installer.App.ViewModels;

/// <summary>One file the zip will hold.</summary>
public sealed partial class SupportPackItem(ErrorReports.PackItem item) : ObservableObject, ITickRow
{
    public ErrorReports.PackItem Item => item;
    public string Title => item.Title;
    public string SizeText => $"{Math.Max(1, (Encoding.UTF8.GetByteCount(item.Text) + 512) / 1024)} KB";
    [ObservableProperty] private int _stt;
    [ObservableProperty] private bool _isChecked = true;
}

/// <summary>"Đóng gói gửi hỗ trợ": what is ticked and shown is what the zip holds, and the zip goes nowhere by itself.</summary>
public sealed partial class SupportPackViewModel : DialogViewModel
{
    private readonly Func<string?> _pick;

    public SupportPackViewModel(IReadOnlyList<ErrorRow> rows, Func<string?> pickPath)
    {
        _pick = pickPath;
        Items = ErrorReports.Pack(rows).Select(i => new SupportPackItem(i)).ToList();
        Number(Items);
        foreach (var i in Items) i.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ITickRow.IsChecked)) Ticked(); };
        Selected = Items.FirstOrDefault();
    }

    protected override IEnumerable<ITickRow> Shown => Items;
    protected override void OnTicked() => SaveCommand.NotifyCanExecuteChanged();
    public List<SupportPackItem> Items { get; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PreviewTitle), nameof(PreviewText))] private SupportPackItem? _selected;
    public string PreviewTitle => Selected is { } s ? "Xem trước: " + s.Title : "Xem trước";
    public string PreviewText => Selected?.Item.Text ?? "";
    [ObservableProperty] private string _note = "";
    public string? SavedPath { get; private set; }

    private bool CanSave() => Items.Any(i => i.IsChecked);
    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task Save()
    {
        Error = null;
        if (_pick() is not { Length: > 0 } path) return;
        var items = Items.Where(i => i.IsChecked).Select(i => i.Item).ToList();
        if (Note.Trim() is { Length: > 0 } note) items.Insert(0, new("mo-ta.txt", "Mô tả", note));
        try { await Task.Run(() => ErrorReports.SavePack(items, path)); }
        catch (Exception ex) { Error = ErrorText.ForUser(ex); return; }
        SavedPath = path;
        Close?.Invoke(true);
    }
}

public sealed record FixedChoice(string Label, string? Version);

/// <summary>"Đánh dấu đã sửa": by a version of SecureInstaller, or the package / driver itself (Version null).</summary>
public sealed partial class MarkFixedViewModel : DialogViewModel
{
    public MarkFixedViewModel(IReadOnlyList<ErrorRow> rows, string? server, string? mine)
    {
        CountText = $"{rows.Count} lỗi đã chọn";
        var package = new FixedChoice("Đã sửa gói phần mềm hoặc driver", null);
        Choices = new[] { server is null ? null : new FixedChoice($"{server} (bản đang có trên máy chủ)", server),
                mine is null || mine == server ? null : new FixedChoice($"{mine} (bản đang chạy trên máy này)", mine), package }.OfType<FixedChoice>().ToList();
        var programOnly = rows.All(r => r.Category is ErrorReports.ProgramCategory or ErrorReports.UpdateCategory);
        _choice = programOnly ? Choices[0] : package;
    }
    protected override IEnumerable<ITickRow> Shown => Array.Empty<ITickRow>();
    public string CountText { get; }
    public List<FixedChoice> Choices { get; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Explain))] private FixedChoice _choice;
    public string? Version => Choice.Version;
    public string Explain => Version is { } v ? $"Máy dùng bản {v} trở lên mà vẫn gặp lỗi này thì dòng hiện lại với chữ “Vẫn còn lỗi”."
        : "Sau lúc đánh dấu mà còn máy gặp lỗi này thì dòng hiện lại với chữ “Vẫn còn lỗi”.";
    [RelayCommand] private void Confirm() => Close?.Invoke(true);
}
