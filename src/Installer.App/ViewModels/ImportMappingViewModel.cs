using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core;
using Installer.Core.Model;
using Installer.Core.Updates;
using Installer.Core.Versioning;

namespace Installer.App.ViewModels;

/// <summary>One choice in the Phần mềm column: a vault package, or a new (hidden) package when <see cref="Id"/> is null.</summary>
public sealed record PackageChoice(string? Id, string Label);

/// <summary>A file the importer did not recognise: ticked rows are imported into the chosen package.</summary>
public sealed partial class ImportMappingRow(Unmapped item, PackageChoice choice) : ObservableObject, ITickRow
{
    public string Key => item.Item.Key;
    public string Name => item.Item.Name;
    public string File => item.Item.File;
    public string Version => (item.Item.DisplayVersion ?? item.Item.Version) is { Length: > 0 } v ? v : "—";
    public bool IsUnsigned => item.Item.Signer is null;
    public string SignerText => item.Item.Signer ?? Strings.ImportUnverified;
    [ObservableProperty] private PackageChoice _choice = choice;
    [ObservableProperty] private int _stt;
    [ObservableProperty] private bool _isChecked = true;
    internal Action? Changed { get; set; }
    partial void OnIsCheckedChanged(bool value) => Changed?.Invoke();
}

/// <summary>"Ghép tệp với phần mềm": pairs each unrecognised file with a vault package or "Tạo gói mới".</summary>
public sealed partial class ImportMappingViewModel : DialogViewModel
{
    public const string NewPackage = "Tạo gói mới";

    public ImportMappingViewModel(IReadOnlyList<Unmapped> items, IEnumerable<PackageEntry> packages)
    {
        // one entry per package id, named as its newest version
        Choices = packages.GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.Aggregate((x, y) => (VersionComparer.Compare(y.Version, x.Version) ?? 0) > 0 ? y : x))
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(p => new PackageChoice(p.Id, p.Name))
            .Prepend(new PackageChoice(null, NewPackage)).ToList();
        Rows = items.Select(i => new ImportMappingRow(i,
            Choices.FirstOrDefault(c => c.Id is not null && i.SuggestedPackageId is { } s && string.Equals(c.Id, s, StringComparison.OrdinalIgnoreCase)) ?? Choices[0])).ToList();
        foreach (var r in Rows) r.Changed = Ticked;
        Number(Rows);
    }

    public IReadOnlyList<PackageChoice> Choices { get; }
    public List<ImportMappingRow> Rows { get; }
    protected override IEnumerable<ITickRow> Shown => Rows;

    /// <summary>Ticked rows by item key → package id (null = new package); an unticked row is left out and skipped.</summary>
    public IReadOnlyDictionary<string, string?> Answer => Rows.Where(r => r.IsChecked).ToDictionary(r => r.Key, r => r.Choice.Id);

    [RelayCommand] private void Confirm() => Close?.Invoke(true);
}
