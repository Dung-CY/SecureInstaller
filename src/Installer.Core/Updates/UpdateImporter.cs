using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Installer.Core.Errors;
using Installer.Core.Install;
using Installer.Core.Model;
using Installer.Core.Platform;
using Installer.Core.Vault;
using Installer.Core.Versioning;

namespace Installer.Core.Updates;

public sealed record Unmapped(UpdateItem Item, string? SuggestedPackageId);

public sealed record ImportReport(int Updated, int Added, List<string> Skipped, List<string> Notes, List<string> Unverified)
{
    /// <summary>"Đã cập nhật N phần mềm[, thêm M phần mềm mới …][, bỏ qua K: tên phiên bản: lý do; …]".</summary>
    public string Summary() =>
        string.Format(Strings.ImportUpdatesDone, Updated)
        + (Added > 0 ? string.Format(Strings.ImportUpdatesNew, Added) : "")
        + (Skipped.Count > 0 ? string.Format(Strings.ImportUpdatesSkipped, Skipped.Count) + ": " + string.Join("; ", Skipped) : "");
}

/// <summary>Brings the installers of an update zip (or bare installer files) into the vault on the admin PC (spec 5.2/5.3).
/// Never runs a file: only its bytes, signature and metadata are read. The zip's claims never override what the file shows.</summary>
public sealed class UpdateImporter(IAdminBackend admin, Func<TempWorkspace> workspace)
{
    static readonly Regex SlugBad = new(@"[^a-z0-9._-]+");
    static readonly Regex SafeVersion = new(@"^[A-Za-z0-9._-]+\z");
    static readonly Regex LeadingVersion = new(@"^\d+(\.\d+)*");

    /// <summary>"Công cụ Đồ họa" → "cong-cu-do-hoa": strip Vietnamese marks, then keep only id-safe characters.</summary>
    public static string Slug(string name)
    {
        var sb = new StringBuilder();
        foreach (var c in name.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(c is 'đ' or 'Đ' ? 'd' : c);
        return SlugBad.Replace(sb.ToString().ToLowerInvariant(), "-").Trim('-');
    }

    /// <summary>The display-name rule built from plain text, matching the name as a whole word.</summary>
    public static string AutoRegex(string name) => "(?<![A-Za-z0-9])" + Regex.Escape(name) + "(?![A-Za-z])";

    public async Task<ImportReport> ImportZipAsync(string zip, Func<IReadOnlyList<Unmapped>, IReadOnlyDictionary<string, string?>> map,
        CancellationToken ct)
    {
        using var ws = workspace();
        var dir = Path.Combine(ws.Path, "files");
        var m = UpdateBundle.Read(zip, dir);
        return await ImportAsync(m.Items, dir, map, ct).ConfigureAwait(false);
    }

    public async Task<ImportReport> ImportFilesAsync(IReadOnlyList<string> installers,
        Func<IReadOnlyList<Unmapped>, IReadOnlyDictionary<string, string?>> map, CancellationToken ct)
    {
        using var ws = workspace();
        var dir = Path.Combine(ws.Path, "files");
        Directory.CreateDirectory(dir);
        var items = new List<UpdateItem>();
        foreach (var src in installers)
        {
            var name = Path.GetFileName(src);
            var file = Path.Combine(dir, name);
            File.Copy(src, file);                                                       // checked and stored from the copy only
            var (product, version, code) = InstallerInfoReader.Read(file);
            var sig = Authenticode.Read(file);
            var signer = sig is { Valid: true } ? sig.Name : null;
            items.Add(new UpdateItem(name, UpdateSources.Manual, product ?? Path.GetFileNameWithoutExtension(name), null, version ?? "",
                name, Sha(file), signer, signer is null, InstallerKindDetector.Detect(file).ToString(), code, UpgradeOf(file), null));
        }
        return await ImportAsync(items, dir, map, ct).ConfigureAwait(false);
    }

    sealed record Checked(UpdateItem Item, string File, string? Signer);

    async Task<ImportReport> ImportAsync(List<UpdateItem> items, string dir,
        Func<IReadOnlyList<Unmapped>, IReadOnlyDictionary<string, string?>> map, CancellationToken ct)
    {
        var report = new ImportReport(0, 0, new(), new(), new());
        int updated = 0, added = 0;
        void Skip(UpdateItem i, string version, string reason) => report.Skipped.Add($"{i.Name} {version}: {reason}");

        // 1-2a. Checks on the file itself: hash first, then its own signature.
        var ok = new List<Checked>();
        foreach (var i in items)
        {
            var file = Path.Combine(dir, i.File);
            if (!string.Equals(Sha(file), i.Sha256, StringComparison.OrdinalIgnoreCase)) { Skip(i, i.Version, Strings.ImportSkipHash); continue; }
            var sig = Authenticode.Read(file);
            if (sig is not null && (!sig.Valid || (i.Signer is { } claimed && claimed != sig.Name)))
            { Skip(i, i.Version, string.Format(Strings.ImportSkipSigner, i.Signer ?? sig.Name)); continue; }
            ok.Add(new Checked(i, file, sig?.Name));
        }

        // Pairing: by source; everything else is asked once. A manual source names no package, so it is always asked.
        string? BySource(UpdateItem i) => UpdateSources.KindOf(i.Source) == UpdateSourceKind.Manual ? null
            : admin.Catalog.Packages.FirstOrDefault(p => p.UpdateSource == i.Source)?.Id;
        var target = new Dictionary<Checked, (bool Known, string? Id)>();
        var unmapped = new List<Unmapped>();
        foreach (var c in ok)
            if (BySource(c.Item) is { } id) target[c] = (true, id);
            else unmapped.Add(new Unmapped(c.Item, Suggest(c.Item)));
        if (unmapped.Count > 0)
        {
            var answer = map(unmapped);
            foreach (var c in ok.Where(c => !target.ContainsKey(c)))
                if (answer.TryGetValue(c.Item.Key, out var id)) target[c] = (true, id);  // a key left out of the answer is not imported
        }

        foreach (var c in ok.Where(target.ContainsKey))
        {
            ct.ThrowIfCancellationRequested();
            var i = c.Item;
            var versions = admin.Catalog.Packages.Where(p => target[c].Id is { } id && Same(p.Id, id)).ToList();
            var newest = versions.Count == 0 ? null : versions.Aggregate((x, y) => (VersionComparer.Compare(y.Version, x.Version) ?? 0) > 0 ? y : x);
            var msi = Path.GetExtension(c.File).Equals(".msi", StringComparison.OrdinalIgnoreCase);
            var (_, fileVersion, fileCode) = InstallerInfoReader.Read(c.File);
            var raw = Blank(i.DisplayVersion) ?? (msi ? Blank(fileVersion) : null) ?? Blank(i.Version) ?? Blank(fileVersion) ?? "";
            var version = SafeVersion.IsMatch(raw) ? raw : LeadingVersion.Match(raw).Value;
            var label = version.Length > 0 ? version : i.Version;

            // 2b. Signature against the package's recorded signer.
            if (newest?.Signer is { } want && c.Signer is { } got && got != want) { Skip(i, label, string.Format(Strings.ImportSkipSigner, want)); continue; }
            if (newest?.Signer is not null && c.Signer is null) { Skip(i, label, Strings.ImportSkipUnsigned); continue; }
            // 3. Packages another system updates (or nobody does).
            if (newest is not null && !UpdateSources.Updatable(newest)) { Skip(i, label, Strings.ImportSkipExternal); continue; }
            // 4. Version.
            if (version.Length == 0) { Skip(i, label, Strings.ImportSkipNoVersion); continue; }
            if (versions.Any(p => Same(p.Version, version) || VersionComparer.Compare(p.Version, version) == 0)) { Skip(i, version, Strings.ImportSkipSame); continue; }
            if (newest is not null && VersionComparer.Compare(version, newest.Version) < 0) { Skip(i, version, Strings.ImportSkipOlder); continue; }
            if (c.Signer is null) report.Unverified.Add($"{i.Name} {version}: {Strings.ImportUnverified}");

            var upgrade = (msi ? UpgradeOf(c.File) : null) ?? Blank(i.UpgradeCode);
            var productCode = msi ? fileCode : null;
            var source = UpdateSources.KindOf(i.Source) == UpdateSourceKind.Manual ? null : i.Source;
            try
            {
                if (newest is not null)
                {
                    await AddVersionAsync(newest, c.File, version, productCode, ct).ConfigureAwait(false);
                    var e = admin.Catalog.Packages.First(p => Same(p.Id, newest.Id) && Same(p.Version, version));
                    admin.UpdatePackageInfo(e.Id, e.Version, e with
                    {
                        UpdateSource = UpdateSources.KindOf(newest.UpdateSource) == UpdateSourceKind.Manual && source is not null ? source : newest.UpdateSource,
                        Signer = newest.Signer ?? c.Signer,
                        UpgradeCode = upgrade ?? newest.UpgradeCode,
                        UninstallBelow = newest.UpgradeCode is { } was && upgrade is not null && !Same(was, upgrade) ? version : newest.UninstallBelow,
                    });
                    updated++;
                    Prune(newest.Id, version, report);
                }
                else
                {
                    AddNew(c, version, productCode, source, upgrade, dir);
                    added++;
                }
            }
            catch (Exception ex) when (ex is UserMessageException or InvalidDataException or IOException or UnauthorizedAccessException)
            {
                Skip(i, version, ex.Message);
            }
        }
        return report with { Updated = updated, Added = added };
    }

    /// <summary>A new version from the newest one: every setting and file kept, only the installer replaced; the old version stays.</summary>
    Task<PackageEntry> AddVersionAsync(PackageEntry ex, string file, string version, string? productCode, CancellationToken ct)
    {
        var kept = new KeptFiles(null, null, ex.Docs, ex.PreScript, ex.PostScript, ex.UninstallScript);
        var d = new PackageDraft(ex.Id, ex.Name, version, ex.InstallerType, file, ex.SilentArgs, ex.TargetDir, ex.TimeoutSec,
            ex.Detect with { ProductCode = productCode ?? ex.Detect.ProductCode }, new(), new(), null, null, null, ex.ScriptTimeoutSec,
            ex.Rules, ex.Uninstall, ex.PostActions, ex.IconPngB64, ex.Kind, null, null, new PackageEdit(ex, kept, true), ex.Data, ex.Order);
        return admin.UpdatePackageFilesAsync(d, keepOld: true, workspace, ct);
    }

    void AddNew(Checked c, string version, string? productCode, string? source, string? upgrade, string dir)
    {
        var i = c.Item;
        var kind = InstallerKindDetector.Detect(c.File);
        var type = kind == InstallerKind.Script ? InstallerType.Script : Path.GetExtension(c.File).ToLowerInvariant() switch
        {
            ".msi" => InstallerType.Msi,
            ".zip" => InstallerType.Zip,
            _ => InstallerType.Exe,
        };
        var stem = Slug(i.Name) is { Length: > 0 } s ? s : Slug(Path.GetFileNameWithoutExtension(c.File));
        var id = stem;
        for (var n = 2; admin.Catalog.Packages.Any(p => Same(p.Id, id)); n++) id = $"{stem}-{n}";
        var d = new PackageDraft(id, i.Name, version, type, c.File, type == InstallerType.Script ? "" : InstallerKindDetector.SilentArgsFor(kind),
            null, 1800, new DetectRule(productCode, AutoRegex(i.Name)), new(), new(), null, null, null, 600, new(), null, Kind: kind);
        var e = admin.AddPackage(PackageSource.Create(d, Path.Combine(dir, "..", "goi-" + id)));
        admin.UpdatePackageInfo(e.Id, e.Version, e with { Hidden = true, UpdateSource = source, Signer = c.Signer, UpgradeCode = upgrade });
    }

    /// <summary>Keeps the new version and the one before it; an older version pinned by a bundle stays and is noted.</summary>
    void Prune(string id, string version, ImportReport report)
    {
        var old = admin.Catalog.Packages.Where(p => Same(p.Id, id))
            .OrderByDescending(p => p.Version, Comparer<string>.Create((a, b) => VersionComparer.Compare(a, b) ?? 0)).Skip(2).ToList();
        foreach (var p in old)
        {
            var pin = (admin.Catalog.Bundles ?? new()).FirstOrDefault(b => b.Items.Any(x => Same(x.PackageId, id) && x.Version is { } v && Same(v, p.Version)));
            if (pin is not null) report.Notes.Add($"{p.Name} {p.Version}: {string.Format(Strings.ImportSkipPinned, pin.Name)}");
            else admin.RemovePackage(p.Id, p.Version);
        }
    }

    /// <summary>The package an unmapped item most likely belongs to: same ProductCode, then UpgradeCode, then name.</summary>
    string? Suggest(UpdateItem i)
    {
        var ps = admin.Catalog.Packages;
        bool NameRule(PackageEntry p)
        {
            try { return p.Detect.DisplayNameRegex is { } r && Regex.IsMatch(i.Name, r, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200)); }
            catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException) { return false; }
        }
        return (ps.FirstOrDefault(p => i.ProductCode is { } pc && p.Detect.ProductCode is { } q && Same(pc, q))
             ?? ps.FirstOrDefault(p => i.UpgradeCode is { } uc && p.UpgradeCode is { } q && Same(uc, q))
             ?? ps.FirstOrDefault(p => Same(p.Name, i.Name))
             ?? ps.FirstOrDefault(NameRule))?.Id;
    }

    static string? UpgradeOf(string file) =>
        Path.GetExtension(file).Equals(".msi", StringComparison.OrdinalIgnoreCase) ? InstallerInfoReader.ReadUpgradeCode(file) : null;

    static string Sha(string file)
    {
        using var s = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(s));
    }

    static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
