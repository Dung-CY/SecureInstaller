using System.IO;
using CommunityToolkit.Mvvm.Input;
using Installer.Core.Updates;

namespace Installer.App.ViewModels;

/// <summary>"Nhập gói cập nhật…": update zips and bare installers into the vault; files not recognised are paired in a dialog.</summary>
public partial class AdminViewModel
{
    /// <summary>Picker for update zips and installers (*.zip;*.exe;*.msi, several files); the app sets it.</summary>
    public Func<IReadOnlyList<string>>? PickUpdateFiles { get; set; }

    // Seams for tests; by default the real importer on this screen's backend.
    internal Func<string, Func<IReadOnlyList<Unmapped>, IReadOnlyDictionary<string, string?>>, Task<ImportReport>>? ImportZip { get; set; }
    internal Func<IReadOnlyList<string>, Func<IReadOnlyList<Unmapped>, IReadOnlyDictionary<string, string?>>, Task<ImportReport>>? ImportFiles { get; set; }

    [RelayCommand(CanExecute = nameof(CanMutate))]
    private async Task ImportUpdates()
    {
        var picked = PickUpdateFiles?.Invoke() ?? Array.Empty<string>();
        if (picked.Count == 0) return;
        var importZip = ImportZip ?? ((z, map) => new UpdateImporter(_backend, _workspaceFactory).ImportZipAsync(z, map, default));
        var importFiles = ImportFiles ?? ((f, map) => new UpdateImporter(_backend, _workspaceFactory).ImportFilesAsync(f, map, default));
        var zips = picked.Where(f => Path.GetExtension(f).Equals(".zip", StringComparison.OrdinalIgnoreCase)).ToList();
        var installers = picked.Except(zips).ToList();

        // The importer runs off the UI thread; the pairing dialog is shown on it. Hủy stops the import before anything is written.
        var ui = SynchronizationContext.Current;
        IReadOnlyDictionary<string, string?> Map(IReadOnlyList<Unmapped> items)
        {
            IReadOnlyDictionary<string, string?>? answer = null;
            void Ask()
            {
                var dlg = new ImportMappingViewModel(items, _backend.Catalog.Packages);
                if (ShowDialog?.Invoke(dlg) == true) answer = dlg.Answer;
            }
            if (ui is null) Ask(); else ui.Send(_ => Ask(), null);
            return answer ?? throw new OperationCanceledException();
        }

        var reports = new List<ImportReport>();
        await Run(() =>
        {
            try
            {
                foreach (var z in zips) reports.Add(importZip(z, Map).GetAwaiter().GetResult());
                if (installers.Count > 0) reports.Add(importFiles(installers, Map).GetAwaiter().GetResult());
            }
            catch (OperationCanceledException) { }   // what came before the cancelled dialog is still reported
        });
        RefreshPackages();
        if (Error is null && reports.Count > 0) Status = ImportStatus(reports);
    }

    /// <summary>The summary line, then "Lưu ý: …" with the notes and the unverified files when there are any.</summary>
    internal static string ImportStatus(IReadOnlyList<ImportReport> reports)
    {
        var all = new ImportReport(reports.Sum(r => r.Updated), reports.Sum(r => r.Added),
            reports.SelectMany(r => r.Skipped).ToList(), reports.SelectMany(r => r.Notes).ToList(), reports.SelectMany(r => r.Unverified).ToList());
        var notes = all.Notes.Concat(all.Unverified).ToList();
        return all.Summary() + (notes.Count > 0 ? "\nLưu ý: " + string.Join("; ", notes) : "");
    }
}
