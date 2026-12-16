using Installer.Core.Crypto;
using System.IO.Compression;
using Installer.Core.Model;

namespace Installer.Core.Vault;

public sealed class VaultAdmin
{
    readonly VaultSession _s;
    readonly Func<string, byte[]?>? _iconFromExe;

    public VaultAdmin(VaultSession session, Func<string, byte[]?>? iconFromExe = null)
    {
        if (!session.IsAdmin || session.SigningPrivateKey is null)
            throw new NotAdminException("Chỉ quản trị viên mới được thực hiện thao tác này");
        if (session.Store.IsReadOnly)
            throw new Errors.UserMessageException("Kho đang ở chế độ chỉ đọc");
        _s = session;
        _iconFromExe = iconFromExe;
    }

    string VaultDir => Path.Combine(_s.Store.Root, "vault");
    string DocsDir(PackageEntry e) => PackageBuilder.DocsDirFor(e, _s.Store.Root);
    string BlobPath(PackageEntry e) => Path.Combine(VaultDir, "packages", e.BlobFile);

    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // Writes a new catalog (Version++, UpdatedAt) and updates the session on success.
    void Commit(List<PackageEntry> packages, KeywordScanConfig? kw = null, List<CrackSignature>? sigs = null, List<Bundle>? bundles = null,
        bool? disableBitLocker = null, SecureBootPolicy? secureBoot = null, bool secureBootSet = false, bool? disableIpv6 = null,
        List<string>? units = null, List<Drivers.DriverInfo>? drivers = null)
    {
        var c = _s.Catalog;
        // Another window or PC saved since this session read the catalog: writing ours would undo its change and could point at
        // package files it deleted. Take the newer catalog instead and let the admin do the change again.
        Catalog? onDisk = null;
        try { onDisk = _s.Store.LoadCatalog(_s.VaultKey); } catch (VaultTamperedException) { }   // a damaged file is replaced by ours
        if (onDisk is not null && onDisk.Version != c.Version)
        {
            _s.Catalog = onDisk;
            throw new Errors.UserMessageException(Strings.VaultChangedElsewhere);
        }
        var next = c with
        {
            Format = 2,
            Version = c.Version + 1,
            UpdatedAt = DateTimeOffset.UtcNow,
            Packages = packages,
            KeywordScan = kw ?? c.KeywordScan,
            CrackSignatures = sigs ?? c.CrackSignatures,
            Bundles = bundles ?? c.Bundles,
            DisableBitLocker = disableBitLocker ?? c.DisableBitLocker,
            DisableIpv6 = disableIpv6 ?? c.DisableIpv6,
            Units = units ?? c.Units,
            Drivers = Installer.Core.Drivers.DriverIds.LinkScanApps(drivers ?? c.Drivers, packages),
            SecureBoot = secureBootSet ? secureBoot : c.SecureBoot
        };
        _s.Store.WriteCatalog(next, _s.VaultKey, _s.SigningPrivateKey!);
        _s.Catalog = next;
    }

    void DeleteFiles(PackageEntry e)
    {
        try { File.Delete(BlobPath(e)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        try { if (Directory.Exists(DocsDir(e))) Directory.Delete(DocsDir(e), true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public PackageEntry AddPackage(string sourceFolder)
    {
        var m = PackageBuilder.ReadManifest(sourceFolder).Entry;
        if (m.Id.StartsWith(Drivers.DriverIds.Prefix, StringComparison.OrdinalIgnoreCase))
            throw new Errors.UserMessageException($"Mã phần mềm không được bắt đầu bằng {Drivers.DriverIds.Prefix} (dành cho driver)");
        if (_s.Catalog.Packages.Any(p => Same(p.Id, m.Id) && Same(p.Version, m.Version)))
            throw new Errors.UserMessageException($"Phần mềm {m.Id} phiên bản {m.Version} đã tồn tại");
        var entry = PackageBuilder.Build(sourceFolder, _s.Store.Root, _iconFromExe);
        if (entry.UninstallBelow is "") entry = entry with { UninstallBelow = null };
        entry = NoManual(entry);
        try { Commit(_s.Catalog.Packages.Append(entry).ToList()); }
        catch (Exception ex) when (ex is not CatalogCommitPendingException) { DeleteFiles(entry); throw; }
        return entry;
    }

    /// <param name="replaceVersion">Edit of one stored version: only that version is replaced, other versions stay.</param>
    public PackageEntry UpdatePackage(string id, string sourceFolder, bool keepOld, string? replaceVersion = null)
    {
        var manifest = PackageBuilder.ReadManifest(sourceFolder);
        var m = manifest.Entry;
        if (!Same(m.Id, id)) throw new InvalidDataException("Trường id trong manifest không khớp với phần mềm cần cập nhật");
        if (!_s.Catalog.Packages.Any(p => Same(p.Id, id)))
            throw new Errors.UserMessageException("Không tìm thấy phần mềm");

        if ((keepOld || replaceVersion != null) && _s.Catalog.Packages.Any(p => Same(p.Id, id) && Same(p.Version, m.Version)
                && !(replaceVersion != null && !keepOld && Same(p.Version, replaceVersion))))
            throw new Errors.UserMessageException($"Phần mềm {m.Id} phiên bản {m.Version} đã tồn tại");

        var entry = PackageBuilder.Build(sourceFolder, _s.Store.Root, _iconFromExe);
        // A repack or a new version keeps the admin's "hidden from the install list" and "who may see it" choices, and the install order
        // unless the manifest names one (the editor always does; a hand-written manifest usually does not).
        var prior = _s.Catalog.Packages.Where(p => Same(p.Id, id) && (replaceVersion == null || Same(p.Version, replaceVersion))).ToList();
        entry = entry with
        {
            Hidden = prior.Any(p => p.Hidden),
            ForUnit = prior.Any(p => p.ForUnit),
            ForGuest = prior.Any(p => p.ForGuest),
            UpdateSource = entry.UpdateSource ?? prior.AsEnumerable().Reverse().Select(p => p.UpdateSource).FirstOrDefault(s => s != null),
            Signer = entry.Signer ?? prior.AsEnumerable().Reverse().Select(p => p.Signer).FirstOrDefault(s => s != null),
            UpgradeCode = entry.UpgradeCode ?? prior.AsEnumerable().Reverse().Select(p => p.UpgradeCode).FirstOrDefault(s => s != null),
            UninstallBelow = (entry.UninstallBelow ?? prior.AsEnumerable().Reverse().Select(p => p.UninstallBelow).FirstOrDefault(s => s != null)) is { Length: > 0 } below ? below : null,
            Description = (entry.Description ?? prior.AsEnumerable().Reverse().Select(p => p.Description).FirstOrDefault(s => s != null)) is { Length: > 0 } desc ? desc : null,
            Order = manifest.OrderGiven || prior.Count == 0 ? entry.Order : prior[0].Order
        };
        entry = NoManual(entry);
        var removed = _s.Catalog.Packages.Where(p => Same(p.Id, id) && (keepOld ? Same(p.Version, m.Version)
            : replaceVersion == null || Same(p.Version, replaceVersion))).ToList();
        var packages = _s.Catalog.Packages.Except(removed).Append(entry).ToList();
        try { Commit(packages); }
        catch (Exception ex) when (ex is not CatalogCommitPendingException) { DeleteFiles(entry); throw; }
        foreach (var old in removed) DeleteFiles(old);
        return entry;
    }

    /// <summary>Drivers are never shown with an icon, so they are not unpacked for one.</summary>
    internal static bool NeedsIcon(Catalog c, PackageEntry p) => !Drivers.DriverIds.IsDriver(c, p.Id) && p.IconPngB64 is null && !string.IsNullOrWhiteSpace(p.InstallerFile)
        && p.InstallerType is InstallerType.Exe or InstallerType.Msi or InstallerType.Zip;

    /// <summary>
    /// Packages stored without an icon (added before .msi/.zip icons were read): each one is unpacked into a protected workspace
    /// just long enough to read its installer's icon, then the catalog is signed once. Returns how many got an icon.
    /// </summary>
    public int FillMissingIcons(Func<Install.TempWorkspace> workspaceFactory, CancellationToken ct = default)
    {
        if (_iconFromExe is null) return 0;
        var found = new Dictionary<PackageEntry, string>();
        var pkgDir = Path.Combine(_s.Store.Root, "vault", "packages");
        foreach (var p in _s.Catalog.Packages.Where(p => NeedsIcon(_s.Catalog, p)))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var ws = workspaceFactory();
                var zipPath = Path.Combine(ws.Path, "p.zip");
                using (var cipher = File.OpenRead(Path.Combine(pkgDir, p.BlobFile)))
                using (var plain = new FileStream(zipPath, FileMode.CreateNew, FileAccess.Write))
                    Crypto.PackageCrypto.Decrypt(cipher, plain, Convert.FromBase64String(p.KeyB64), ct);
                using var za = System.IO.Compression.ZipFile.OpenRead(zipPath);
                if (za.GetEntry("installer/" + p.InstallerFile.Replace('\\', '/')) is not { } installer) continue;
                var file = Path.Combine(ws.Path, Path.GetFileName(p.InstallerFile));
                installer.ExtractToFile(file);
                if (_iconFromExe(file) is { Length: > 0 and <= PackageBuilder.MaxIconBytes } png) found[p] = Convert.ToBase64String(png);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { }                                                         // a damaged package keeps the default icon
        }
        if (found.Count > 0) Commit(_s.Catalog.Packages.Select(p => found.TryGetValue(p, out var b64) ? p with { IconPngB64 = b64 } : p).ToList());
        return found.Count;
    }

    /// <summary>Rewrites only the metadata of one stored package and re-signs the catalog; blob, hash and keys are kept.</summary>
    // "manual" is the default (null): stored as null so an editor save leaves the entry (and its hash) unchanged.
    static PackageEntry NoManual(PackageEntry e) => e.UpdateSource == Updates.UpdateSources.Manual ? e with { UpdateSource = null } : e;

    public PackageEntry UpdatePackageInfo(string id, string version, PackageEntry updated)
    {
        var old = _s.Catalog.Packages.FirstOrDefault(p => Same(p.Id, id) && Same(p.Version, version))
                  ?? throw new Errors.UserMessageException("Không tìm thấy phần mềm");
        if (!Same(updated.Id, id)) throw new InvalidDataException("Trường id không khớp với phần mềm cần cập nhật");
        if (!System.Text.RegularExpressions.Regex.IsMatch(updated.Version ?? "", @"^[A-Za-z0-9._-]+\z"))
            throw new InvalidDataException("Trường version chứa ký tự không hợp lệ");
        if (!Same(updated.Version!, version) && _s.Catalog.Packages.Any(p => Same(p.Id, id) && Same(p.Version, updated.Version!)))
            throw new Errors.UserMessageException($"Phần mềm {id} phiên bản {updated.Version} đã tồn tại");
        if (old.InstallerType == InstallerType.Msi && !string.IsNullOrWhiteSpace(updated.SilentArgs) &&
            PackageBuilder.MsiTokens(updated.SilentArgs).Any(t => t[0] is '/' or '-'))
            throw new InvalidDataException("silent_args của phần mềm MSI chỉ được chứa thuộc tính dạng TÊN=giá_trị (không dùng /qn, /norestart...)");
        if (updated.Data is { } data && Install.DataCopier.Validate(data) is { } dataErr) throw new InvalidDataException(dataErr);
        var entry = NoManual(updated) with
        {
            InstallerType = old.InstallerType, InstallerFile = old.InstallerFile, Docs = old.Docs, PreScript = old.PreScript,
            PostScript = old.PostScript, UninstallScript = old.UninstallScript, Scripts = old.Scripts, Extras = old.Extras,
            BlobFile = old.BlobFile, Sha256 = old.Sha256, KeyB64 = old.KeyB64, DocsKeyB64 = old.DocsKeyB64, BlobSize = old.BlobSize
        };
        Commit(_s.Catalog.Packages.Select(p => p == old ? entry : p).ToList());
        return entry;
    }

    /// <summary>Signer of every version of <paramref name="id"/>, signed once (the importer checks against the newest version's).</summary>
    public int SetSigner(string id, string signer)
    {
        var n = _s.Catalog.Packages.Count(p => Same(p.Id, id));
        if (n == 0) throw new Errors.UserMessageException("Không tìm thấy phần mềm");
        Commit(_s.Catalog.Packages.Select(p => Same(p.Id, id) ? p with { Signer = signer } : p).ToList());
        return n;
    }

    /// <summary>"Cán bộ đơn vị" / "Khách" flags of the given versions (null keeps a flag), signed once. Returns how many changed;
    /// none changed = nothing committed.</summary>
    public int SetVisibility(IEnumerable<(string Id, string Version)> rows, bool? forUnit, bool? forGuest)
    {
        var keys = rows.ToList();
        var n = 0;
        var packages = _s.Catalog.Packages.Select(p =>
        {
            if (!keys.Any(k => Same(k.Id, p.Id) && Same(k.Version, p.Version))) return p;
            var q = p with { ForUnit = forUnit ?? p.ForUnit, ForGuest = forGuest ?? p.ForGuest };
            if (q.ForUnit != p.ForUnit || q.ForGuest != p.ForGuest) n++;
            return q;
        }).ToList();
        if (n > 0) Commit(packages);
        return n;
    }

    /// <summary>Edit with file changes: unpacks the stored package into a protected workspace, merges the draft over it and re-packs.</summary>
    public async Task<PackageEntry> UpdatePackageFilesAsync(PackageDraft d, bool keepOld, Func<Install.TempWorkspace> workspaceFactory,
        CancellationToken ct = default)
    {
        var edit = d.Edit ?? throw new ArgumentException("Thiếu thông tin sửa", nameof(d));
        var ex = _s.Catalog.Packages.FirstOrDefault(p => Same(p.Id, edit.Existing.Id) && Same(p.Version, edit.Existing.Version))
                 ?? throw new Errors.UserMessageException("Không tìm thấy phần mềm");
        var k = edit.Kept;
        using var ws = workspaceFactory();
        var repo = new Repository.PortableRepositorySource(_s, null!); // WriteLog is never called here
        if (!await Install.InstallService.ExtractAsync(repo, ex, ws, new Progress<Install.InstallProgress>(), ct).ConfigureAwait(false))
            throw new InvalidDataException(Strings.PackageCorrupt);
        var root = Path.GetFullPath(Path.Combine(ws.Path, "pkg"));

        string Under(string sub, string rel)
        {
            var dir = Path.GetFullPath(Path.Combine(root, sub)) + Path.DirectorySeparatorChar;
            var p = Path.GetFullPath(Path.Combine(dir, rel));
            if (!p.StartsWith(dir, StringComparison.OrdinalIgnoreCase) || !File.Exists(p) || (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"Không tìm thấy file trong gói: {sub}\\{rel}");
            return p;
        }
        var oldSub = ex.InstallerType == InstallerType.Script ? "scripts" : "installer";
        var installer = d.InstallerPath ?? (k.Installer is { } i ? Under(oldSub, i) : throw new InvalidDataException("Chọn file cài"));
        var entries = (k.Extras ?? PackageBuilder.ExtraNames(root, ex))
            .Select(r => new ExtraFile(File.Exists(Path.Combine(root, oldSub, r)) ? Under(oldSub, r) : Under("extras", r), r))
            .Concat(d.ExtraEntries ?? new()).ToList();
        var docsKey = Convert.FromBase64String(ex.DocsKeyB64 ?? ex.KeyB64);
        var keptDocs = new List<string>();
        foreach (var name in k.Docs)
        {
            await using var src = await repo.OpenDocBlobAsync(ex, name, ct).ConfigureAwait(false); // validates the name
            var path = Path.Combine(ws.Path, "docs", name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using (var dst = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                Crypto.PackageCrypto.Decrypt(src, dst, docsKey);
            keptDocs.Add(path);
        }
        var resolved = d with
        {
            InstallerPath = installer, ExtraEntries = entries, DocFiles = keptDocs.Concat(d.DocFiles).ToList(),
            PreScriptPath = d.PreScriptPath ?? (k.PreScript is { } a ? Under("scripts", a) : null),
            PostScriptPath = d.PostScriptPath ?? (k.PostScript is { } b ? Under("scripts", b) : null),
            UninstallScriptPath = d.UninstallScriptPath ?? (k.UninstallScript is { } c ? Under("scripts", c) : null),
            Edit = null
        };
        var dir = PackageSource.Create(resolved, Path.Combine(ws.Path, "src"));
        return UpdatePackage(ex.Id, dir, keepOld, ex.Version);
    }

    public void RemovePackage(string id, string? version)
    {
        var removed = _s.Catalog.Packages
            .Where(p => Same(p.Id, id) && (version is null || Same(p.Version, version))).ToList();
        if (removed.Count == 0) throw new Errors.UserMessageException("Không tìm thấy phần mềm");
        Commit(_s.Catalog.Packages.Except(removed).ToList(),
            drivers: DriverList.Any(d => Same(d.PackageId, id)) ? DriverList.Where(d => !Same(d.PackageId, id)).ToList() : null);
        foreach (var e in removed) DeleteFiles(e);
    }

    List<Drivers.DriverInfo> DriverList => _s.Catalog.Drivers ?? new();

    /// <summary>A checked WHQL driver folder becomes a hidden Zip package (installer\ = the folder, installer_file = the main INF)
    /// built by PackageBuilder like any package, plus its DriverInfo; one commit.</summary>
    /// <param name="cat">Test seam for the .cat signature check; default DriverCheck.ReadCat.</param>
    public Drivers.DriverInfo AddDriver(string folder, Func<string, Drivers.CatSignature>? cat = null)
    {
        var d = Drivers.DriverCheck.Check(folder, cat);
        if (DriverList.Any(x => Same(x.CatSha256, d.CatSha256)) || _s.Catalog.Packages.Any(p => Same(p.Id, d.PackageId)))
            throw new Errors.UserMessageException(Strings.DriverExists);
        var infs = Drivers.DriverCheck.X64Infs(folder);
        var mainInf = infs.First(i => i.Inf.Class is { } c && Same(c, d.Class)).Path;
        // An x86-only INF was not checked and pnputil refuses it on 64-bit Windows: it stays out of the package.
        var skip = Directory.EnumerateFiles(folder, "*.inf").Except(infs.Select(i => i.Path)).ToHashSet();
        var src = Path.Combine(Path.GetTempPath(), "SI_drv_" + Guid.NewGuid().ToString("N"));
        PackageEntry entry;
        try
        {
            var inst = Path.Combine(src, "installer");
            foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                if (skip.Contains(f)) continue;
                var to = Path.Combine(inst, Path.GetRelativePath(folder, f));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(f, to);
            }
            var version = Drivers.InfFile.SplitDriverVer(d.DriverVer).Version?.ToString() ?? "1.0";
            File.WriteAllText(Path.Combine(src, "manifest.json"), System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["id"] = d.PackageId, ["name"] = d.Name, ["version"] = version, ["installer_type"] = "zip",
                ["installer_file"] = Path.GetFileName(mainInf), ["hidden"] = true, ["docs"] = Array.Empty<string>()
            }));
            entry = PackageBuilder.Build(src, _s.Store.Root);
        }
        finally { try { Directory.Delete(src, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
        try { Commit(_s.Catalog.Packages.Append(entry).ToList(), drivers: DriverList.Append(d).ToList()); }
        catch (Exception ex) when (ex is not CatalogCommitPendingException) { DeleteFiles(entry); throw; }
        return DriverList.First(x => Same(x.PackageId, d.PackageId));
    }

    public void RemoveDriver(string packageId)
    {
        if (!DriverList.Any(x => Same(x.PackageId, packageId))) throw new Errors.UserMessageException("Không tìm thấy driver");
        var removed = _s.Catalog.Packages.Where(p => Same(p.Id, packageId)).ToList();
        Commit(_s.Catalog.Packages.Except(removed).ToList(), drivers: DriverList.Where(x => !Same(x.PackageId, packageId)).ToList());
        foreach (var e in removed) DeleteFiles(e);
    }

    /// <summary>The scanner app offered after this driver installs; null = none.</summary>
    public void SetScanApp(string packageId, string? appId)
    {
        if (!DriverList.Any(x => Same(x.PackageId, packageId))) throw new Errors.UserMessageException("Không tìm thấy driver");
        Commit(_s.Catalog.Packages, drivers: DriverList.Select(x => Same(x.PackageId, packageId) ? x with { ScanAppId = appId, ScanAppPicked = true } : x).ToList());
    }

    /// <summary>Replaces the official unit list (already normalised and de-duplicated by the caller).</summary>
    public void UpdateUnits(List<string> units) => Commit(_s.Catalog.Packages, units: units);

    /// <summary>Guest mode on: store the vault key wrapped with the public guest key. Off: delete that wrap (not just hide the button).</summary>
    public void SetGuest(bool enabled)
    {
        var meta = _s.Store.Meta;
        var wrap = enabled ? Convert.ToBase64String(KeyWrap.Wrap(_s.VaultKey, VaultStore.GuestKek(meta.VaultId))) : null;
        _s.Store.UpdateMeta(meta with { GuestWrappedVkB64 = wrap });
    }

    public void AddUser(string username, string password, UserRole role)
    {
        if (string.IsNullOrWhiteSpace(username)) throw new ArgumentException("Tên đăng nhập trống", nameof(username));
        var meta = _s.Store.Meta;
        if (meta.Users.Any(u => Same(u.Username, username)))
            throw new Errors.UserMessageException("Tên đăng nhập đã tồn tại");
        var salt = KeyDerivation.NewSalt();
        var kek = KeyDerivation.DeriveKek(password, salt);
        var user = new UserEntry(username, role, Convert.ToBase64String(salt),
            Convert.ToBase64String(KeyWrap.Wrap(_s.VaultKey, kek)),
            role == UserRole.Admin ? Convert.ToBase64String(KeyWrap.Wrap(_s.SigningPrivateKey!, kek)) : null, 0, null);
        _s.Store.UpdateMeta(meta with { Users = meta.Users.Append(user).ToList() });
    }

    public void RemoveUser(string username)
    {
        var meta = _s.Store.Meta;
        var target = meta.Users.FirstOrDefault(u => Same(u.Username, username))
                     ?? throw new Errors.UserMessageException("Không tìm thấy người dùng");
        if (target.WrappedSigningKeyB64 != null && meta.Users.Count(u => u.WrappedSigningKeyB64 != null) <= 1)
            throw new Errors.UserMessageException("Không thể xóa quản trị viên cuối cùng");
        _s.Store.UpdateMeta(meta with { Users = meta.Users.Where(u => u != target).ToList() });
    }

    /// <summary>New password, and optionally a new role: making someone admin wraps the signing key with the new password,
    /// which is why a role change always goes with a password reset. The last admin and the admin's own account keep admin.</summary>
    public void SetPassword(string username, string newPassword, UserRole? role = null)
    {
        if (string.IsNullOrEmpty(newPassword)) throw new Errors.UserMessageException("Mật khẩu mới không được để trống");
        var meta = _s.Store.Meta;
        var target = meta.Users.FirstOrDefault(u => Same(u.Username, username))
                     ?? throw new Errors.UserMessageException("Không tìm thấy người dùng");
        var admin = role switch { UserRole.Admin => true, UserRole.User => false, _ => target.WrappedSigningKeyB64 != null };
        if (!admin && target.WrappedSigningKeyB64 != null)
        {
            if (Same(target.Username, _s.Username)) throw new Errors.UserMessageException("Không thể bỏ quyền quản trị của chính mình");
            if (meta.Users.Count(u => u.WrappedSigningKeyB64 != null) <= 1) throw new Errors.UserMessageException("Phải còn ít nhất một quản trị viên");
        }
        var salt = KeyDerivation.NewSalt();
        var kek = KeyDerivation.DeriveKek(newPassword, salt);
        var updated = target with
        {
            Role = admin ? UserRole.Admin : UserRole.User,
            SaltB64 = Convert.ToBase64String(salt),
            WrappedVkB64 = Convert.ToBase64String(KeyWrap.Wrap(_s.VaultKey, kek)),
            WrappedSigningKeyB64 = admin ? Convert.ToBase64String(KeyWrap.Wrap(_s.SigningPrivateKey!, kek)) : null,
            FailedAttempts = 0,
            LockedUntil = null
        };
        _s.Store.UpdateMeta(meta with { Users = meta.Users.Select(u => u == target ? updated : u).ToList() });
    }

    public void UpdateSettings(KeywordScanConfig keywordScan, List<CrackSignature> signatures,
        bool disableBitLocker, SecureBootPolicy secureBoot, bool disableIpv6) =>
        Commit(_s.Catalog.Packages, keywordScan, signatures, disableBitLocker: disableBitLocker, secureBoot: secureBoot, secureBootSet: true, disableIpv6: disableIpv6);

    /// <summary>Replaces the imported known-machine list (used by the "Danh sách máy" report).</summary>

    static readonly System.Text.RegularExpressions.Regex BundleId = new(@"^[A-Za-z0-9._-]+\z");

    void ValidateBundle(Bundle b)
    {
        if (string.IsNullOrEmpty(b.Id) || !BundleId.IsMatch(b.Id))
            throw new InvalidDataException("Mã bộ cài đặt không hợp lệ");
        if (string.IsNullOrWhiteSpace(b.Name)) throw new InvalidDataException("Tên bộ cài đặt trống");
        if (b.Items is null || b.Items.Count == 0) throw new InvalidDataException("Bộ cài đặt không có phần mềm nào");
        var seen = new HashSet<(string, string?)>();
        foreach (var it in b.Items)
            if (!seen.Add((it.PackageId.ToLowerInvariant(), it.Version?.ToLowerInvariant())))
                throw new InvalidDataException($"Bộ cài đặt có phần mềm bị lặp: {it.PackageId}");
        foreach (var (item, pkg) in BundleResolver.Resolve(_s.Catalog, b))
            if (pkg is null)
                throw new InvalidDataException($"Bộ cài đặt tham chiếu phần mềm không có trong kho: {item.PackageId}");
    }

    List<Bundle> Bundles => _s.Catalog.Bundles ?? new();

    public bool HasBundle(string id) => Bundles.Any(x => Same(x.Id, id));

    public Bundle AddBundle(Bundle b)
    {
        ValidateBundle(b);
        if (Bundles.Any(x => Same(x.Id, b.Id))) throw new Errors.UserMessageException("Bộ cài đặt đã tồn tại");
        Commit(_s.Catalog.Packages, bundles: Bundles.Append(b).ToList());
        return b;
    }

    public Bundle UpdateBundle(Bundle b)
    {
        ValidateBundle(b);
        if (!Bundles.Any(x => Same(x.Id, b.Id))) throw new Errors.UserMessageException("Không tìm thấy bộ cài đặt");
        Commit(_s.Catalog.Packages, bundles: Bundles.Select(x => Same(x.Id, b.Id) ? b : x).ToList());
        return b;
    }

    public void RemoveBundle(string id)
    {
        if (!Bundles.Any(x => Same(x.Id, id))) throw new Errors.UserMessageException("Không tìm thấy bộ cài đặt");
        Commit(_s.Catalog.Packages, bundles: Bundles.Where(x => !Same(x.Id, id)).ToList());
    }
}
