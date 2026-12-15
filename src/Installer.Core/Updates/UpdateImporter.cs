using System.Globalization;
using System.IO.Compression;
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
public sealed class UpdateImporter(IAdminBackend admin, Func<TempWorkspace> workspace, Func<string, SignerInfo?>? signature = null)
{
    /// <summary>Item kind of a winget "portable" program: a bare exe stored as a zip package (spec §5.1).</summary>
    public const string Portable = "Portable";
    /// <summary>Item kind of a zipped USB printer/scanner driver folder fetched from the Microsoft Update Catalog.</summary>
    public const string Driver = "Driver";

    /// <summary>Called for each driver once it is in the vault (off the UI thread), so it is known even when a later item fails.</summary>
    public Action<Drivers.DriverInfo>? DriverAdded { get; init; }

    readonly Func<string, SignerInfo?> _signature = signature ?? Authenticode.Read;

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
    /// <summary>Any space between the words: an installer may list itself with a no-break space (KES 14.2) where its MSI has a plain one.</summary>
    public static string AutoRegex(string name) => "(?<![A-Za-z0-9])" + Regex.Escape(name).Replace(@"\ ", @"\s+") + "(?![A-Za-z])";

    public async Task<ImportReport> ImportZipAsync(string zip, Func<IReadOnlyList<Unmapped>, IReadOnlyDictionary<string, string?>> map,
        CancellationToken ct)
    {
        using var ws = workspace();
        var dir = Path.Combine(ws.Path, "files");
        var m = UpdateBundle.Read(zip, dir);
        return await ImportAsync(m.Items.Select(i => (i, Path.Combine(dir, i.File))).ToList(), ws.Path, map, ct).ConfigureAwait(false);
    }

    public async Task<ImportReport> ImportFilesAsync(IReadOnlyList<string> installers,
        Func<IReadOnlyList<Unmapped>, IReadOnlyDictionary<string, string?>> map, CancellationToken ct)
    {
        using var ws = workspace();
        var items = new List<(UpdateItem, string)>();
        var unreadable = new List<string>();
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (src, n) in installers.Select((s, n) => (s, n)))
        {
            var name = Path.GetFileName(src);
            try
            {
                var dir = Path.Combine(ws.Path, "files", n.ToString(CultureInfo.InvariantCulture));   // two picked files may share a name
                Directory.CreateDirectory(dir);
                var file = Path.Combine(dir, name);
                File.Copy(src, file);                                                       // checked and stored from the copy only
                var key = name;
                for (var k = 2; !keys.Add(key); k++) key = $"{name} ({k})";
                var (product, version, code) = InstallerInfoReader.Read(file);
                var sig = _signature(file);
                var signer = sig is { Valid: true } ? sig.Name : null;
                items.Add((new UpdateItem(key, UpdateSources.Manual, product ?? Path.GetFileNameWithoutExtension(name), null, version ?? "",
                    name, Sha(file), signer, signer is null, InstallerKindDetector.Detect(file).ToString(), code, UpgradeOf(file), null), file));
            }
            catch (Exception ex) when (Recoverable(ex)) { unreadable.Add($"{name}: {ErrorText.ForUser(ex)}"); }
        }
        return await ImportAsync(items, ws.Path, map, ct, unreadable).ConfigureAwait(false);
    }

    /// <summary>An item that passed the file checks. Codes are the file's own (MSI) where it has them, else the item's claim;
    /// MsiUpgradeCode is only the file's own.</summary>
    sealed record Checked(UpdateItem Item, string File, string? Signer, bool Msi, string? FileVersion, string? ProductCode, string? UpgradeCode,
        string? MsiUpgradeCode);

    static string Label(string name, string version) => version.Length > 0 ? $"{name} {version}" : name;

    async Task<ImportReport> ImportAsync(List<(UpdateItem Item, string File)> items, string workDir,
        Func<IReadOnlyList<Unmapped>, IReadOnlyDictionary<string, string?>> map, CancellationToken ct, List<string>? skipped = null)
    {
        var report = new ImportReport(0, 0, skipped ?? new(), new(), new());
        int updated = 0, added = 0;
        void Skip(UpdateItem i, string version, string reason) => report.Skipped.Add($"{Label(i.Name, version)}: {reason}");

        // 1-2a. Checks on the file itself: hash first, then its own signature against what the item claims.
        var ok = new List<Checked>();
        foreach (var (i, file) in items)
        {
            if (Same(i.Kind, Driver)) continue;   // below, once the pairing is settled
            try
            {
                if (!string.Equals(Sha(file), i.Sha256, StringComparison.OrdinalIgnoreCase)) { Skip(i, i.Version, Strings.ImportSkipHash); continue; }
                var sig = _signature(file);
                if (sig is not null && i.Signer is { } claimed && claimed != sig.Name) { Skip(i, i.Version, string.Format(Strings.ImportSkipSigner, claimed)); continue; }
                // an offline admin PC missing a root cannot tell; that is not the vendor's signature being wrong
                if (sig is { Valid: false, ChainUntrusted: true }) { Skip(i, i.Version, Strings.ImportSkipChainUntrusted); continue; }
                if (sig is { Valid: false }) { Skip(i, i.Version, string.Format(Strings.ImportSkipSigner, i.Signer ?? sig.Name)); continue; }
                if (sig is null && (i.Signer is not null || !i.Unsigned)) { Skip(i, i.Version, Strings.ImportSkipUnsigned); continue; }
                var msi = Path.GetExtension(file).Equals(".msi", StringComparison.OrdinalIgnoreCase);
                var (_, fileVersion, fileCode) = InstallerInfoReader.Read(file);
                var fileUpgrade = msi ? UpgradeOf(file) : null;
                var stored = Same(i.Kind, Portable) ? WrapInZip(file, workDir) : file;
                ok.Add(new Checked(i, stored, sig?.Name, msi, fileVersion, msi ? fileCode : null, fileUpgrade ?? Blank(i.UpgradeCode), fileUpgrade));
            }
            catch (Exception ex) when (Recoverable(ex)) { Skip(i, i.Version, ErrorText.ForUser(ex)); }
        }

        // Pairing: by source, or for a manual item by one unambiguous package; everything else is asked once.
        var target = new Dictionary<Checked, string?>();
        var unmapped = new List<Unmapped>();
        foreach (var c in ok)
            if (Auto(c) is { } id) target[c] = id;
            else unmapped.Add(new Unmapped(c.Item, Suggest(c.Item)));
        if (unmapped.Count > 0)
        {
            var answer = map(unmapped);
            foreach (var c in ok.Where(c => !target.ContainsKey(c)))
                if (answer.TryGetValue(c.Item.Key, out var id)) target[c] = id;
                else Skip(c.Item, c.Item.Version, Strings.ImportSkipUnmapped);
        }

        // after the pairing dialog: Hủy there must leave nothing of the zip in the vault
        foreach (var (i, file) in items.Where(x => Same(x.Item.Kind, Driver))) ImportDriver(i, file, workDir, report, ct);

        foreach (var c in ok.Where(target.ContainsKey))
        {
            ct.ThrowIfCancellationRequested();
            var i = c.Item;
            var version = new[] { i.DisplayVersion, c.Msi ? c.FileVersion : null, i.Version, c.FileVersion }
                .Select(Usable).FirstOrDefault(v => v.Length > 0) ?? "";
            var label = version.Length > 0 ? version : Usable(i.Version);
            try
            {
                var versions = admin.Catalog.Packages.Where(p => target[c] is { } id && Same(p.Id, id)).ToList();
                var newest = versions.Count == 0 ? null : versions.Aggregate((x, y) => (VersionComparer.Compare(y.Version, x.Version) ?? 0) > 0 ? y : x);

                // 2b. Signature against the package's recorded signer.
                if (newest?.Signer is { } want && c.Signer is { } got && got != want) { Skip(i, label, string.Format(Strings.ImportSkipSigner, want)); continue; }
                if (newest?.Signer is not null && c.Signer is null) { Skip(i, label, Strings.ImportSkipUnsigned); continue; }
                // 3. Packages another system updates (or nobody does).
                if (newest is not null && !UpdateSources.Updatable(newest)) { Skip(i, label, Strings.ImportSkipExternal); continue; }
                // 4. Version.
                if (version.Length == 0) { Skip(i, label, Strings.ImportSkipNoVersion); continue; }
                var source = UpdateSources.KindOf(i.Source) == UpdateSourceKind.Manual ? null : i.Source;
                var older = versions.Any(p => Same(p.Version, version) || VersionComparer.Compare(p.Version, version) == 0) ? Strings.ImportSkipSame
                    : newest is not null && VersionComparer.Compare(version, newest.Version) < 0 ? Strings.ImportSkipOlder : null;
                if (older is not null)
                {
                    Skip(i, version, older);
                    // the pairing the admin chose is kept, so the next zip does not ask again (step 3 already left external/pinned)
                    if (newest is not null && source is not null && UpdateSources.KindOf(newest.UpdateSource) == UpdateSourceKind.Manual)
                        Settle(newest, newest with { UpdateSource = source }, report);
                    continue;
                }

                PackageEntry e;
                if (newest is not null)
                {
                    e = await AddVersionAsync(newest, c, version, ct).ConfigureAwait(false);
                    updated++;
                    Settle(e, e with
                    {
                        UpdateSource = UpdateSources.KindOf(newest.UpdateSource) == UpdateSourceKind.Manual && source is not null ? source : newest.UpdateSource,
                        Signer = newest.Signer ?? c.Signer,
                        UpgradeCode = c.UpgradeCode ?? newest.UpgradeCode,
                        // only an MSI to MSI change of product line: other installers' codes are claims, not what Windows Installer upgrades by
                        UninstallBelow = c.Msi && newest.InstallerType == InstallerType.Msi && newest.UpgradeCode is { } was
                            && c.MsiUpgradeCode is { } now && !Same(was, now) ? version : newest.UninstallBelow,
                    }, report);
                    Prune(newest.Id, report);
                }
                else
                {
                    e = AddNew(c, version, workDir);
                    added++;
                    Settle(e, e with { UpdateSource = source, Signer = c.Signer, UpgradeCode = c.UpgradeCode }, report);
                }
                if (c.Signer is null) report.Unverified.Add($"{Label(i.Name, version)} — {Strings.ImportUnverified}");
            }
            catch (Exception ex) when (Recoverable(ex)) { Skip(i, label, ErrorText.ForUser(ex)); }
        }
        return report with { Updated = updated, Added = added };
    }

    /// <summary>A zipped driver folder from the Cập nhật app: unpacked (zip-slip checked) and handed to AddDriver, which runs every
    /// WHQL check itself. Never paired with a package. Already in the vault = a note; any other refusal = skipped with its message.</summary>
    void ImportDriver(UpdateItem i, string zip, string workDir, ImportReport report, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            if (!string.Equals(Sha(zip), i.Sha256, StringComparison.OrdinalIgnoreCase)) { report.Skipped.Add($"{Label(i.Name, i.Version)}: {Strings.ImportSkipHash}"); return; }
            var dir = Path.Combine(workDir, "driver-" + Guid.NewGuid().ToString("N")[..8]);
            InstallService.ExtractZip(zip, dir, ct);
            var d = admin.AddDriver(dir);
            report.Notes.Add($"Đã thêm driver {d.Name}.");
            DriverAdded?.Invoke(d);
        }
        catch (UserMessageException ex) when (ex.Message == Strings.DriverExists) { report.Notes.Add($"{Label(i.Name, i.Version)}: {ex.Message}"); }
        catch (Exception ex) when (Recoverable(ex)) { report.Skipped.Add($"{Label(i.Name, i.Version)}: {ErrorText.ForUser(ex)}"); }
    }

    /// <summary>The source, signer and codes written after the version exists; a failure leaves the version in and is noted.</summary>
    void Settle(PackageEntry e, PackageEntry wanted, ImportReport report)
    {
        if (wanted == e) return;
        try { admin.UpdatePackageInfo(e.Id, e.Version, wanted); }
        catch (Exception ex) when (Recoverable(ex)) { report.Notes.Add($"{Label(e.Name, e.Version)}: {ErrorText.ForUser(ex)}"); }
    }

    /// <summary>A vault-safe version, or "" when the value has none (a value like "10.1 (x64)" keeps only its leading digits).</summary>
    static string Usable(string? v) => Blank(v) is not { } t ? "" : SafeVersion.IsMatch(t) ? t : LeadingVersion.Match(t).Value;

    /// <summary>The package an item pairs with without asking: its source; for a manual item, exactly one package with the
    /// same UpgradeCode, the same MSI ProductCode, or the same verified signer and a matching id or name rule.</summary>
    string? Auto(Checked c)
    {
        var i = c.Item;
        var ps = admin.Catalog.Packages;
        if (UpdateSources.KindOf(i.Source) != UpdateSourceKind.Manual) return ps.FirstOrDefault(p => p.UpdateSource == i.Source)?.Id;
        var ids = ps.Where(p => (c.UpgradeCode is { } u && p.UpgradeCode is { } pu && Same(u, pu))
                || (c.ProductCode is { } pc && p.Detect.ProductCode is { } q && Same(pc, q))
                || (c.Signer is { } s && p.Signer == s && (Same(Slug(i.Name), p.Id) || NameRule(p, i.Name))))
            .Select(p => p.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return ids.Count == 1 ? ids[0] : null;
    }

    static InstallerType TypeOf(string file, InstallerKind kind) => kind == InstallerKind.Script ? InstallerType.Script
        : Path.GetExtension(file).ToLowerInvariant() switch { ".msi" => InstallerType.Msi, ".zip" => InstallerType.Zip, _ => InstallerType.Exe };

    static string ArgsFor(InstallerType type, InstallerKind kind) => type is InstallerType.Script or InstallerType.Msi ? "" : InstallerKindDetector.SilentArgsFor(kind);

    /// <summary>A new version from the newest one: every setting and file kept, only the installer replaced; the old version stays.
    /// When the installer technology changed (type, or a kind whose default switches the admin never edited) the detector's
    /// type, kind and switches replace the old ones.</summary>
    Task<PackageEntry> AddVersionAsync(PackageEntry ex, Checked c, string version, CancellationToken ct)
    {
        var kind = InstallerKindDetector.Detect(c.File);
        var type = TypeOf(c.File, kind);
        // An unrecognised exe of the same type keeps the admin's switches.
        var redo = type != ex.InstallerType
            || (kind != ex.Kind && kind != InstallerKind.Unknown && ex.SilentArgs == InstallerKindDetector.SilentArgsFor(ex.Kind));
        var (useType, useKind, args) = redo ? (type, kind, ArgsFor(type, kind)) : (ex.InstallerType, ex.Kind, ex.SilentArgs);
        // An MSI is detected by its own ProductCode only: unreadable means none, never the old version's.
        var code = useType == InstallerType.Msi ? c.ProductCode : ex.InstallerType == InstallerType.Msi ? null : ex.Detect.ProductCode;
        var targetDir = useType == InstallerType.Zip && ex.TargetDir is null ? DefaultZipDir(ex.Name, ex.Id) : ex.TargetDir;
        var kept = new KeptFiles(null, null, ex.Docs, ex.PreScript, ex.PostScript, ex.UninstallScript);
        var d = new PackageDraft(ex.Id, ex.Name, version, useType, c.File, args, targetDir, ex.TimeoutSec,
            ex.Detect with { ProductCode = code }, new(), new(), null, null, null, ex.ScriptTimeoutSec,
            ex.Rules, ex.Uninstall, ex.PostActions, ex.IconPngB64, useKind, null, null, new PackageEdit(ex, kept, true), ex.Data, ex.Order);
        return admin.UpdatePackageFilesAsync(d, keepOld: true, workspace, ct);
    }

    /// <summary>A new package with the detector's settings, stored hidden in the same commit that adds it.</summary>
    PackageEntry AddNew(Checked c, string version, string workDir)
    {
        var i = c.Item;
        var kind = InstallerKindDetector.Detect(c.File);
        var type = TypeOf(c.File, kind);
        var stem = Slug(i.Name) is { Length: > 0 } s ? s : Slug(Path.GetFileNameWithoutExtension(c.File));
        var id = stem;
        for (var n = 2; admin.Catalog.Packages.Any(p => Same(p.Id, id)); n++) id = $"{stem}-{n}";
        var targetDir = type == InstallerType.Zip ? DefaultZipDir(i.Name, id) : null;
        var d = new PackageDraft(id, i.Name, version, type, c.File, ArgsFor(type, kind), targetDir, 1800,
            new DetectRule(c.ProductCode, AutoRegex(i.Name)), new(), new(), null, null, null, 600, new(), null, Kind: kind, Hidden: true);
        return admin.AddPackage(PackageSource.Create(d, Path.Combine(workDir, "goi-" + Guid.NewGuid().ToString("N")[..8])));
    }

    /// <summary>Keeps the new version and the one before it; an older version pinned by a bundle stays and is noted.</summary>
    void Prune(string id, ImportReport report)
    {
        var old = admin.Catalog.Packages.Where(p => Same(p.Id, id))
            .OrderByDescending(p => p.Version, Comparer<string>.Create((a, b) => VersionComparer.Compare(a, b) ?? 0)).Skip(2).ToList();
        foreach (var p in old)
        {
            var pin = (admin.Catalog.Bundles ?? new()).FirstOrDefault(b => b.Items.Any(x => Same(x.PackageId, id) && x.Version is { } v && Same(v, p.Version)));
            if (pin is not null) report.Notes.Add($"{p.Name} {p.Version}: {string.Format(Strings.ImportSkipPinned, pin.Name)}");
            else
                try { admin.RemovePackage(p.Id, p.Version); }
                catch (Exception ex) when (Recoverable(ex)) { report.Notes.Add($"{Label(p.Name, p.Version)}: {ErrorText.ForUser(ex)}"); }
        }
    }

    /// <summary>The package an unmapped item most likely belongs to: same ProductCode, then UpgradeCode, then name.</summary>
    string? Suggest(UpdateItem i)
    {
        var ps = admin.Catalog.Packages;
        return (ps.FirstOrDefault(p => i.ProductCode is { } pc && p.Detect.ProductCode is { } q && Same(pc, q))
             ?? ps.FirstOrDefault(p => i.UpgradeCode is { } uc && p.UpgradeCode is { } q && Same(uc, q))
             ?? ps.FirstOrDefault(p => Same(p.Name, i.Name))
             ?? ps.FirstOrDefault(p => NameRule(p, i.Name)))?.Id;
    }

    static bool NameRule(PackageEntry p, string name)
    {
        try { return p.Detect.DisplayNameRegex is { } r && Regex.IsMatch(name, r, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200)); }
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException) { return false; }
    }

    /// <summary>A portable program as a one-entry zip beside the work files; its signature was checked on the exe itself.</summary>
    static string WrapInZip(string exe, string workDir)
    {
        var dir = Path.Combine(workDir, "portable-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var zip = Path.Combine(dir, Path.GetFileNameWithoutExtension(exe) + ".zip");
        using var z = ZipFile.Open(zip, ZipArchiveMode.Create);
        z.CreateEntryFromFile(exe, Path.GetFileName(exe));
        return zip;
    }

    static string? UpgradeOf(string file) =>
        Path.GetExtension(file).Equals(".msi", StringComparison.OrdinalIgnoreCase) ? InstallerInfoReader.ReadUpgradeCode(file) : null;

    static string Sha(string file)
    {
        using var s = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(s));
    }

    // A pending catalog commit is not a failure of one item: it goes up so the screen shows its own message.
    static bool Recoverable(Exception ex) => ex is not (OperationCanceledException or CatalogCommitPendingException);

    static string DefaultZipDir(string name, string id)
    {
        var folder = string.Concat(name.Where(ch => !Path.GetInvalidFileNameChars().Contains(ch))).Trim();
        return @"%ProgramFiles%\" + (folder.Length > 0 ? folder : id);
    }

    static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
