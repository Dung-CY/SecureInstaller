using CommunityToolkit.Mvvm.Input;

namespace Installer.App.ViewModels;

/// <summary>"Cách khắc phục": what went wrong with one queue item and the steps that fix it. Closing it lets the queue carry on.</summary>
public partial class FixHelpViewModel : DialogViewModel
{
    /// <param name="left">Items still waiting in the queue; null when reopened from the row (no queue line).</param>
    /// <param name="background">The queue is minimised and keeps running while the box is open.</param>
    public FixHelpViewModel(QueueInstallViewModel queue, QueueItem item, int? left, bool background = false)
    {
        var help = item.Help!;
        Title = $"{(queue.IsUninstall ? "Gỡ" : "Cài")} {item.Name} {item.Version} không thành công";
        Explain = $"{help.Label} — {help.Explain}";
        Steps = help.Steps.Select((s, i) => $"{i + 1}. {s}").ToList();
        Remaining = left switch
        {
            null when background => $"Hàng đợi vẫn {(queue.IsUninstall ? "gỡ" : "cài")} tiếp phía sau; xem lại ở thẻ hàng đợi góc màn hình.",
            null => "",
            0 => "Đây là phần mềm cuối trong hàng đợi.",
            _ => $"Còn {left} phần mềm trong hàng đợi — đóng hộp này để {(queue.IsUninstall ? "gỡ" : "cài")} tiếp.",
        };
        OkText = left > 0 ? $"Đã hiểu, {(queue.IsUninstall ? "gỡ" : "cài")} tiếp" : "Đã hiểu";
        _copyText = $"{Title}\n{help.Label}\n{item.Detail}";
    }

    private readonly string _copyText;
    public string Title { get; }
    public string Explain { get; }
    public IReadOnlyList<string> Steps { get; }
    public string Remaining { get; }
    public bool HasRemaining => Remaining != "";
    public string OkText { get; }

    protected override IEnumerable<ITickRow> Shown => Array.Empty<ITickRow>();

    [RelayCommand] private void Ok() => Close?.Invoke(true);

    [RelayCommand]
    private void Copy()
    {
        try { System.Windows.Clipboard.SetText(_copyText); Status = "Đã chép chi tiết lỗi."; }
        catch { Status = "Không chép được, hãy thử lại."; } // the clipboard may be held by another program
    }
}
