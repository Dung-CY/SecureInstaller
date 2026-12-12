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
        var drivers = new List<Installer.Core.Drivers.DriverInfo>();
        var importZip = ImportZip ?? ((z, map) => new UpdateImporter(_backend, _workspaceFactory) { DriverAdded = drivers.Add }.ImportZipAsync(z, map, default));
        var importFiles = ImportFiles ?? ((f, map) => new UpdateImporter(_backend, _workspaceFactory).ImportFilesAsync(f, map, default));
        var zips = picked.Where(f => Path.GetExtension(f).Equals(".zip", StringComparison.OrdinalIgnoreCase)).ToList();
        var installers = picked.Except(zips).ToList();

        // The importer runs off the UI thread; the pairing dialog is shown on it. Hủy stops that zip (or the installer batch)
        // before anything of it is written; the other picked files go on.
        var ui = SynchronizationContext.Current;
        IReadOnlyDictionary<string, string?> Map(IReadOnlyList<Unmapped> items)
        {
            IReadOnlyDictionary<string, string?>? answer = null;
            void Ask()
            {
                var dlg = new ImportMappingViewModel(items, SoftwarePackages.ToList());
                if (ShowDialog?.Invoke(dlg) == true) answer = dlg.Answer;
            }
            if (ui is null) Ask(); else ui.Send(_ => Ask(), null);
            return answer ?? throw new MappingCancelled();
        }

        var reports = new List<ImportReport>();
        await Run(() =>
        {
            void One(Func<Task<ImportReport>> import)
            {
                try { reports.Add(import().GetAwaiter().GetResult()); }
                catch (MappingCancelled) { }   // only Hủy is silent; any other cancellation is an error through Run
            }
            foreach (var z in zips) One(() => importZip(z, Map));
            if (installers.Count > 0) One(() => importFiles(installers, Map));
        });
        foreach (var d in drivers) LogDriverAdd(d);
        RefreshPackages();
        if (Error is null && reports.Count > 0) Status = ImportStatus(reports);
    }

    /// <summary>Hủy in the pairing dialog (an OperationCanceledException, so the importer lets it through untouched).</summary>
    private sealed class MappingCancelled : OperationCanceledException;

    /// <summary>The summary line, then "Lưu ý: …" with the notes and the unverified files when there are any.</summary>
    internal static string ImportStatus(IReadOnlyList<ImportReport> reports)
    {
        var all = new ImportReport(reports.Sum(r => r.Updated), reports.Sum(r => r.Added),
            reports.SelectMany(r => r.Skipped).ToList(), reports.SelectMany(r => r.Notes).ToList(), reports.SelectMany(r => r.Unverified).ToList());
        var notes = all.Notes.Concat(all.Unverified).ToList();
        return all.Summary() + (notes.Count > 0 ? "\nLưu ý: " + string.Join("; ", notes) : "");
    }
}
