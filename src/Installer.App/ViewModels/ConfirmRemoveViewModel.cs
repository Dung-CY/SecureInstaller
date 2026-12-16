using CommunityToolkit.Mvvm.Input;

namespace Installer.App.ViewModels;

/// <summary>"Gỡ N phần mềm khỏi máy?" before the Gỡ tab starts its queue (mockup 27b); true = Gỡ.</summary>
public sealed partial class ConfirmRemoveViewModel : DialogViewModel
{
    public ConfirmRemoveViewModel(IReadOnlyList<RemoveRow> rows)
    {
        Rows = rows;
        Title = rows.Count == 1 ? $"Gỡ {rows[0].Name} khỏi máy?" : $"Gỡ {rows.Count} phần mềm khỏi máy?";
        ConfirmText = rows.Count == 1 ? "Gỡ" : $"Gỡ {rows.Count} phần mềm";
    }

    protected override IEnumerable<ITickRow> Shown => Array.Empty<ITickRow>();
    public IReadOnlyList<RemoveRow> Rows { get; }
    public string Title { get; }
    public string ConfirmText { get; }
    [RelayCommand] private void Confirm() => Close?.Invoke(true);
}
