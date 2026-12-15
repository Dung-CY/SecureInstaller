using System.Reflection;
using System.Security.Cryptography;
using Installer.Core.Install;
using Installer.Core.Model;
using Installer.Core.Platform;
using Installer.Core.Updates;
using Installer.Core.Vault;

namespace Installer.Core.Tests.Updates;

public class UpdateImporterTests : IDisposable
{
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "SI_imp_" + Guid.NewGuid().ToString("N"), "Dự án 1");
    static readonly DateTimeOffset T0 = new(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);
    const string Src = "winget:Vendor.App";

    public UpdateImporterTests() => Directory.CreateDirectory(_tmp);
    public void Dispose() { try { Directory.Delete(Path.GetDirectoryName(_tmp)!, true); } catch { } }

    FolderAdminBackend NewVault()
    {
        var root = Path.Combine(_tmp, "Kho");
        VaultStore.Create(root, "admin", "pw-1");
        var s = VaultStore.Open(root).Unlock("admin", "pw-1", T0);
        return new FolderAdminBackend(s, null, Path.Combine(root, "logs"), Path.Combine(_tmp, "fb"));
    }

    TempWorkspace Ws() => TempWorkspace.Create(Path.Combine(_tmp, "ws"));
    UpdateImporter Importer(IAdminBackend a) => new(a, Ws);

    string File_(string name, string text)
    {
        var dir = Path.Combine(_tmp, "f-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        var p = Path.Combine(dir, name); File.WriteAllText(p, text); return p;
    }

    string Signed(string name)
    {
        var dir = Path.Combine(_tmp, "s-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        var p = Path.Combine(dir, name); File.Copy(typeof(object).Assembly.Location, p); return p;
    }

    static string Sha(string p) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))).ToLowerInvariant();
    static readonly string MsSigner = Authenticode.Read(typeof(object).Assembly.Location)!.Name;

    static (UpdateItem, string) Item(string path, string version, string key = "k1", string source = Src, string name = "Vendor App",
        string? signer = null, string? upgrade = null, string? sha = null) =>
        (new UpdateItem(key, source, name, "Vendor", version, Path.GetFileName(path), sha ?? Sha(path), signer, signer is null,
            "script", null, upgrade, null), path);

    string Zip(params (UpdateItem, string)[] items) => UpdateBundle.Write(Path.Combine(_tmp, "zips"), T0, items);

    /// <summary>A script package with a pre script, data, order and the visibility flags set, as an admin would have it.</summary>
    PackageEntry AddScriptPackage(IAdminBackend a, string id, string version, string? source = Src, string? signer = null,
        string? upgrade = null, bool hidden = true, bool exe = false)
    {
        var inst = exe ? Signed("setup-" + version + ".exe") : File_("setup-" + version + ".cmd", "echo " + version);
        var pre = File_("truoc.ps1", "Write-Host truoc");
        var d = new PackageDraft(id, "Vendor App", version, exe ? InstallerType.Exe : InstallerType.Script, inst, exe ? "/S" : "", null, 900,
            new DetectRule(null, UpdateImporter.AutoRegex("Vendor App")), new(), new(), null, pre, null, 300, new(), null,
            Kind: exe ? InstallerKind.Unknown : InstallerKind.Script, Data: new DataCopy(@"C:\DuLieuApp", ["*"]), Order: InstallOrder.First);
        var e = a.AddPackage(PackageSource.Create(d, Path.Combine(_tmp, "src-" + Guid.NewGuid().ToString("N")[..6])));
        return a.UpdatePackageInfo(id, version, e with { Hidden = hidden, ForUnit = true, UpdateSource = source, Signer = signer, UpgradeCode = upgrade });
    }

    static IReadOnlyDictionary<string, string?> NoAsk(IReadOnlyList<Unmapped> u) => throw new Xunit.Sdk.XunitException("map must not be called");

    List<PackageEntry> Versions(IAdminBackend a, string id) => a.Catalog.Packages.Where(p => p.Id == id).ToList();

    [Fact]
    public async Task New_version_inherits_settings_and_keeps_one_previous()
    {
        var a = NewVault();
        AddScriptPackage(a, "app", "1.0");
        var r1 = await Importer(a).ImportZipAsync(Zip(Item(File_("setup-2.cmd", "echo 2"), "2.0")), NoAsk, default);
        var r2 = await Importer(a).ImportZipAsync(Zip(Item(File_("setup-3.cmd", "echo 3"), "3.0")), NoAsk, default);
        Assert.Equal(1, r1.Updated); Assert.Equal(1, r2.Updated);
        Assert.Equal(["2.0", "3.0"], Versions(a, "app").Select(p => p.Version).OrderBy(v => v));
        var n = Versions(a, "app").Single(p => p.Version == "3.0");
        Assert.True(n.Hidden); Assert.True(n.ForUnit);
        Assert.Equal(InstallOrder.First, n.Order);
        Assert.Equal(@"C:\DuLieuApp", n.Data!.TargetDir);
        Assert.Equal("truoc.ps1", n.PreScript);
        Assert.Equal("Write-Host truoc", n.Scripts!.Pre);
        Assert.Equal("setup-3.cmd", n.InstallerFile);
        Assert.Equal(900, n.TimeoutSec);
        Assert.Equal(Src, n.UpdateSource);
        Assert.Equal("Vendor App 3.0 — " + Strings.ImportUnverified, r2.Unverified.Single());
    }

    [Fact]
    public async Task First_import_asks_once_and_remembers_the_source()
    {
        var a = NewVault();
        AddScriptPackage(a, "app", "1.0", source: null);
        AddScriptPackage(a, "other", "1.0", source: null);
        var calls = 0;
        IReadOnlyList<Unmapped>? seen = null;
        IReadOnlyDictionary<string, string?> Map(IReadOnlyList<Unmapped> u)
        {
            calls++; seen = u;
            return new Dictionary<string, string?> { ["k1"] = "app", ["k2"] = "other" };
        }
        var zip = Zip(Item(File_("a2.cmd", "a"), "2.0", "k1", "winget:V.A", "Vendor App"),
                      Item(File_("b2.cmd", "b"), "2.0", "k2", "winget:V.B", "Other"));
        var r = await Importer(a).ImportZipAsync(zip, Map, default);
        Assert.Equal(1, calls);
        Assert.Equal(2, seen!.Count);
        Assert.Equal("app", seen.Single(u => u.Item.Key == "k1").SuggestedPackageId);
        Assert.Equal(2, r.Updated);
        Assert.Equal("winget:V.A", Versions(a, "app").Single(p => p.Version == "2.0").UpdateSource);

        var zip3 = Zip(Item(File_("a3.cmd", "a3"), "3.0", "k1", "winget:V.A"), Item(File_("b3.cmd", "b3"), "3.0", "k2", "winget:V.B"));
        var r3 = await Importer(a).ImportZipAsync(zip3, NoAsk, default);
        Assert.Equal(2, r3.Updated);
    }

    [Fact]
    public async Task New_package_starts_hidden_and_is_counted_as_added()
    {
        var a = NewVault();
        AddScriptPackage(a, "cong-cu-do-hoa", "1.0", source: null);
        var r = await Importer(a).ImportZipAsync(Zip(Item(File_("cc.cmd", "x"), "4.1", source: "winget:CC", name: "Công cụ Đồ họa")),
            u => u.ToDictionary(x => x.Item.Key, _ => (string?)null), default);
        Assert.Equal(1, r.Added); Assert.Equal(0, r.Updated);
        var p = Versions(a, "cong-cu-do-hoa-2").Single();
        Assert.True(p.Hidden);
        Assert.Equal("4.1", p.Version);
        Assert.Equal("Công cụ Đồ họa", p.Name);
        Assert.Equal("winget:CC", p.UpdateSource);
        Assert.Equal(InstallerType.Script, p.InstallerType);
        Assert.Equal(UpdateImporter.AutoRegex("Công cụ Đồ họa"), p.Detect.DisplayNameRegex);
    }

    [Theory]
    [InlineData("Kaspersky\u00A0Endpoint Security for Windows", true)]   // how KES 14.2 lists itself; its MSI says a plain space
    [InlineData("Kaspersky  Endpoint Security for Windows", true)]
    [InlineData("Kaspersky Endpoint Security for Windows Server", true)]
    [InlineData("KasperskyEndpoint Security for Windows", false)]
    [InlineData("My Kaspersky Endpoint Security for Windowsx", false)]
    public void The_automatic_name_rule_takes_any_space_between_words(string listed, bool match) =>
        Assert.Equal(match, System.Text.RegularExpressions.Regex.IsMatch(listed, UpdateImporter.AutoRegex("Kaspersky Endpoint Security for Windows")));

    [Fact]
    public async Task Importing_twice_or_an_older_zip_changes_nothing()
    {
        var a = NewVault();
        AddScriptPackage(a, "app", "1.0");
        var older = Zip(Item(File_("s1.cmd", "x"), "0.9"));
        var newer = Zip(Item(File_("s2.cmd", "y"), "2.0"));
        await Importer(a).ImportZipAsync(newer, NoAsk, default);
        var before = a.Catalog.Packages.ToList();
        var again = await Importer(a).ImportZipAsync(newer, NoAsk, default);
        var old = await Importer(a).ImportZipAsync(older, NoAsk, default);
        Assert.Equal(before, a.Catalog.Packages);
        Assert.Equal("Vendor App 2.0: " + Strings.ImportSkipSame, again.Skipped.Single());
        Assert.Equal("Vendor App 0.9: " + Strings.ImportSkipOlder, old.Skipped.Single());
        Assert.Equal(0, again.Updated + again.Added + old.Updated + old.Added);
    }

    [Fact]
    public async Task A_tampered_item_is_skipped_and_the_rest_import()
    {
        var a = NewVault();
        AddScriptPackage(a, "app", "1.0");
        AddScriptPackage(a, "b", "1.0", source: "winget:B");
        var bad = Item(File_("s2.cmd", "y"), "2.0", sha: new string('0', 64));
        var good = Item(File_("b2.cmd", "z"), "2.0", "k2", "winget:B", "B");
        var r = await Importer(a).ImportZipAsync(Zip(bad, good), NoAsk, default);
        Assert.Equal("Vendor App 2.0: " + Strings.ImportSkipHash, r.Skipped.Single());
        Assert.Equal(1, r.Updated);
        Assert.Equal(["1.0"], Versions(a, "app").Select(p => p.Version));
        Assert.Contains(Versions(a, "b"), p => p.Version == "2.0");
    }

    [Fact]
    public async Task Signer_change_is_refused_and_unsigned_on_a_signed_package_is_refused()
    {
        var a = NewVault();
        AddScriptPackage(a, "app", "1.0", signer: "CN=Other, O=Other");
        AddScriptPackage(a, "b", "1.0", source: "winget:B", signer: MsSigner);
        AddScriptPackage(a, "c", "1.0", source: "winget:C");
        // A file whose bytes were changed after signing, listed with its own (matching) hash: the signature is no longer valid.
        var broken = Signed("c2.exe");
        using (var f = new FileStream(broken, FileMode.Open, FileAccess.ReadWrite)) { f.Position = 1000; var b = f.ReadByte(); f.Position = 1000; f.WriteByte((byte)(b ^ 0xFF)); }
        var r = await Importer(a).ImportZipAsync(Zip(
            Item(Signed("app2.exe"), "2.0", signer: MsSigner),
            Item(File_("b2.cmd", "b"), "2.0", "k2", "winget:B", "B"),
            Item(broken, "2.0", "k3", "winget:C", "C", signer: MsSigner)), NoAsk, default);
        Assert.Equal(0, r.Updated);
        Assert.Contains("Vendor App 2.0: " + string.Format(Strings.ImportSkipSigner, "CN=Other, O=Other"), r.Skipped);
        Assert.Contains("B 2.0: " + Strings.ImportSkipUnsigned, r.Skipped);
        Assert.Contains("C 2.0: " + string.Format(Strings.ImportSkipSigner, MsSigner), r.Skipped);
        Assert.Equal(3, a.Catalog.Packages.Count);
    }

    [Fact]
    public async Task A_changed_signer_is_saved_on_every_version_and_the_next_import_follows_it()
    {
        var a = NewVault();
        AddScriptPackage(a, "app", "1.0", signer: "CN=Other, O=Other");
        var refused = await Importer(a).ImportZipAsync(Zip(Item(Signed("app2.exe"), "2.0", signer: MsSigner)), NoAsk, default);
        Assert.Equal(0, refused.Updated);

        Assert.Equal(1, a.SetSigner("app", MsSigner));
        var r = await Importer(a).ImportZipAsync(Zip(Item(Signed("app2b.exe"), "2.0", signer: MsSigner)), NoAsk, default);
        Assert.Equal(1, r.Updated);

        Assert.Equal(2, a.SetSigner("APP", "CN=Hang Moi"));   // every version, id case ignored
        Assert.All(Versions(a, "app"), p => Assert.Equal("CN=Hang Moi", p.Signer));
        var old = await Importer(a).ImportZipAsync(Zip(Item(Signed("app3.exe"), "3.0", signer: MsSigner)), NoAsk, default);
        Assert.Equal("Vendor App 3.0: " + string.Format(Strings.ImportSkipSigner, "CN=Hang Moi"), old.Skipped.Single());
        Assert.Throws<Installer.Core.Errors.UserMessageException>(() => a.SetSigner("khong-co", MsSigner));
    }

    [Fact]
    public void Changing_the_signer_after_another_window_saved_is_refused()
    {
        var a = NewVault();
        AddScriptPackage(a, "app", "1.0");
        var other = new FolderAdminBackend(VaultStore.Open(Path.Combine(_tmp, "Kho")).Unlock("admin", "pw-1", T0), null, Path.Combine(_tmp, "Kho", "logs"), Path.Combine(_tmp, "fb"));
        other.SetVisibility([("app", "1.0")], false, null);
        var ex = Assert.Throws<Installer.Core.Errors.UserMessageException>(() => a.SetSigner("app", MsSigner));
        Assert.Equal(Strings.VaultChangedElsewhere, ex.Message);
        Assert.Null(Versions(a, "app").Single().Signer);
    }

    [Fact]
    public async Task A_signed_file_listed_as_unsigned_sets_the_signer_from_the_file()
    {
        var a = NewVault();
        AddScriptPackage(a, "app", "1.0", exe: true);
        var r = await Importer(a).ImportZipAsync(Zip(Item(Signed("app2.exe"), "2.0")), NoAsk, default);
        Assert.Equal(1, r.Updated);
        Assert.Empty(r.Unverified);
        Assert.Equal(MsSigner, Versions(a, "app").Single(p => p.Version == "2.0").Signer);
    }

    [Theory]
    [InlineData(UpdateSources.External)]
    [InlineData(UpdateSources.Pinned)]
    public async Task External_package_is_skipped(string source)
    {
        var a = NewVault();
        AddScriptPackage(a, "app", "1.0", source: source);
        var r = await Importer(a).ImportZipAsync(Zip(Item(File_("s2.cmd", "y"), "2.0", source: "winget:X")),
            _ => new Dictionary<string, string?> { ["k1"] = "app" }, default);
        Assert.Equal("Vendor App 2.0: " + Strings.ImportSkipExternal, r.Skipped.Single());
        Assert.Single(a.Catalog.Packages);
    }

    string Msi(string name, string upgrade)
    {
        var dir = Path.Combine(_tmp, "m-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        var p = Path.Combine(dir, name); Installer.Core.Tests.Platform.TestMsi.Create(p, upgrade); return p;
    }

    const string UcA = "{11111111-1111-1111-1111-111111111111}", UcB = "{22222222-2222-2222-2222-222222222222}";

    [Fact]
    public async Task Changed_upgrade_code_sets_uninstall_below()
    {
        var a = NewVault();
        var d = new PackageDraft("app", "Vendor App", "1.0", InstallerType.Msi, Msi("app-1.0.msi", UcA), "", null, 900,
            new DetectRule(null, UpdateImporter.AutoRegex("Vendor App")), new(), new(), null, null, null, 300, new(), null, Kind: InstallerKind.Msi);
        var e = a.AddPackage(PackageSource.Create(d, Path.Combine(_tmp, "src-msi")));
        a.UpdatePackageInfo("app", "1.0", e with { UpdateSource = Src, UpgradeCode = UcA });
        // The file's own UpgradeCode counts, not the zip's claim.
        await Importer(a).ImportZipAsync(Zip(Item(Msi("app-2.0.msi", UcA), "2.0", upgrade: UcB)), NoAsk, default);
        Assert.Null(Versions(a, "app").Single(p => p.Version == "2.0").UninstallBelow);
        await Importer(a).ImportZipAsync(Zip(Item(Msi("app-3.0.msi", UcB), "3.0", upgrade: UcA)), NoAsk, default);
        var p3 = Versions(a, "app").Single(p => p.Version == "3.0");
        Assert.Equal("3.0", p3.UninstallBelow);
        Assert.Equal(UcB, p3.UpgradeCode);
        await Importer(a).ImportZipAsync(Zip(Item(Msi("app-4.0.msi", UcB), "4.0")), NoAsk, default);
        Assert.Equal("3.0", Versions(a, "app").Single(p => p.Version == "4.0").UninstallBelow);
    }

    [Fact]
    public async Task A_claimed_upgrade_code_change_on_a_non_msi_package_does_not_set_uninstall_below()
    {
        var a = NewVault();
        AddScriptPackage(a, "app", "1.0", upgrade: UcA);
        await Importer(a).ImportZipAsync(Zip(Item(File_("s2.cmd", "y"), "2.0", upgrade: UcB)), NoAsk, default);
        Assert.Null(Versions(a, "app").Single(p => p.Version == "2.0").UninstallBelow);
        AddScriptPackage(a, "exe", "1.0", source: "winget:E", upgrade: UcA, exe: true);
        await Importer(a).ImportZipAsync(Zip(Item(Msi("exe-2.0.msi", UcB), "2.0", "k2", "winget:E", "E")), NoAsk, default);
        Assert.Null(Versions(a, "exe").Single(p => p.Version == "2.0").UninstallBelow);   // old one was not an MSI
    }

    [Fact]
    public async Task A_chain_not_trusted_here_has_its_own_reason_and_a_different_name_stays_a_signer_mismatch()
    {
        var a = NewVault();
        AddScriptPackage(a, "app", "1.0");
        AddScriptPackage(a, "b", "1.0", source: "winget:B");
        var untrusted = Signed("app2.exe");
        var other = Signed("b2.exe");
        var imp = new UpdateImporter(a, Ws, f => f.EndsWith(".exe") ? new SignerInfo(MsSigner, false, ChainUntrusted: true) : Authenticode.Read(f));
        var r = await imp.ImportZipAsync(Zip(Item(untrusted, "2.0", signer: MsSigner),
            Item(other, "2.0", "k2", "winget:B", "B", signer: "CN=Other")), NoAsk, default);
        Assert.Equal(["Vendor App 2.0: " + Strings.ImportSkipChainUntrusted, "B 2.0: " + string.Format(Strings.ImportSkipSigner, "CN=Other")], r.Skipped);
        Assert.Equal(0, r.Updated);
    }

    [Fact]
    public async Task A_mapped_item_skipped_as_same_or_older_still_records_its_source()
    {
        var a = NewVault();
        AddScriptPackage(a, "app", "2.0", source: null);
        AddScriptPackage(a, "ext", "2.0", source: UpdateSources.External);
        var calls = 0;
        var zip = Zip(Item(File_("s1.cmd", "x"), "1.0", source: "winget:V.A"), Item(File_("e1.cmd", "e"), "1.0", "k2", "winget:V.E", "E"));
        var r = await Importer(a).ImportZipAsync(zip, u => { calls++; return new Dictionary<string, string?> { ["k1"] = "app", ["k2"] = "ext" }; }, default);
        Assert.Equal("Vendor App 1.0: " + Strings.ImportSkipOlder, r.Skipped[0]);
        Assert.Equal("winget:V.A", Versions(a, "app").Single().UpdateSource);
        Assert.Equal(UpdateSources.External, Versions(a, "ext").Single().UpdateSource);
        await Importer(a).ImportZipAsync(Zip(Item(File_("s2.cmd", "y"), "2.0", source: "winget:V.A")), NoAsk, default);   // not asked again
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task A_winget_portable_exe_becomes_a_zip_package()
    {
        var a = NewVault();
        var (item, path) = Item(Signed("tool.exe"), "1.0", source: "winget:P", name: "Portable Tool", signer: MsSigner);
        var r = await Importer(a).ImportZipAsync(Zip((item with { Kind = "Portable" }, path)),
            u => u.ToDictionary(x => x.Item.Key, _ => (string?)null), default);
        Assert.Equal(1, r.Added);
        var p = a.Catalog.Packages.Single();
        Assert.Equal(InstallerType.Zip, p.InstallerType);
        Assert.Equal("tool.zip", p.InstallerFile);
        Assert.Equal(@"%ProgramFiles%\Portable Tool", p.TargetDir);
        Assert.Equal(MsSigner, p.Signer);
    }

    [Fact]
    public async Task Bundle_pinned_version_is_not_deleted_and_noted()
    {
        var a = NewVault();
        AddScriptPackage(a, "app", "1.0");
        a.AddBundle(new Bundle("bo", "Bộ văn phòng", "", [new BundleItem("app", "1.0")]));
        await Importer(a).ImportZipAsync(Zip(Item(File_("s2.cmd", "y"), "2.0")), NoAsk, default);
        var r = await Importer(a).ImportZipAsync(Zip(Item(File_("s3.cmd", "z"), "3.0")), NoAsk, default);
        Assert.Equal(["1.0", "2.0", "3.0"], Versions(a, "app").Select(p => p.Version).OrderBy(v => v));
        Assert.Equal("Vendor App 1.0: " + string.Format(Strings.ImportSkipPinned, "Bộ văn phòng"), r.Notes.Single());
    }

    [Fact]
    public async Task Bare_files_import_like_a_zip()
    {
        var a = NewVault();
        AddScriptPackage(a, "app", "1.0", source: null, exe: true);
        var file = Signed("vendor-setup.exe");
        IReadOnlyList<Unmapped>? seen = null;
        var r = await Importer(a).ImportFilesAsync([file], u => { seen = u; return new Dictionary<string, string?> { ["vendor-setup.exe"] = "app" }; }, default);
        var item = seen!.Single().Item;
        Assert.Equal(UpdateSources.Manual, item.Source);
        Assert.Equal(MsSigner, item.Signer);
        Assert.Equal(1, r.Updated);
        var v = System.Diagnostics.FileVersionInfo.GetVersionInfo(file).ProductVersion!;
        var p = Versions(a, "app").Single(p => p.Version != "1.0");
        Assert.StartsWith(p.Version, v);
        Assert.Equal(MsSigner, p.Signer);
        Assert.Null(p.UpdateSource);                                                     // a manual import never records a source
    }

    /// <summary>Forwards to the real backend but throws <see cref="Error"/> from the named method.</summary>
    public class FailingInfo : DispatchProxy
    {
        public IAdminBackend Inner = null!;
        public string Method = nameof(IAdminBackend.UpdatePackageInfo);
        public Exception Error = new Installer.Core.Errors.UserMessageException("mất kết nối");
        protected override object? Invoke(MethodInfo? m, object?[]? args)
        {
            if (m!.Name == Method) throw Error;
            try { return m.Invoke(Inner, args); }
            catch (TargetInvocationException ex) { throw ex.InnerException!; }
        }
        public static IAdminBackend Wrap(IAdminBackend inner, string? method = null, Exception? error = null)
        {
            var p = Create<IAdminBackend, FailingInfo>();
            var f = (FailingInfo)(object)p;
            f.Inner = inner; f.Method = method ?? f.Method; f.Error = error ?? f.Error;
            return p;
        }
    }

    [Theory]
    [InlineData(nameof(IAdminBackend.AddPackage))]
    [InlineData(nameof(IAdminBackend.UpdatePackageFilesAsync))]
    public async Task A_pending_catalog_commit_is_not_swallowed(string method)
    {
        var a = NewVault();
        AddScriptPackage(a, "app", "1.0");
        var pending = FailingInfo.Wrap(a, method, new CatalogCommitPendingException(new IOException("ký chưa xong")));
        var zip = Zip(Item(File_("s2.cmd", "y"), "2.0"), Item(File_("n.cmd", "n"), "1.0", "k2", "winget:N", "New"));
        await Assert.ThrowsAsync<CatalogCommitPendingException>(() =>
            new UpdateImporter(pending, Ws).ImportZipAsync(zip, u => u.ToDictionary(x => x.Item.Key, _ => (string?)null), default));
    }

    [Fact]
    public async Task An_unreadable_picked_file_is_a_skip_line_and_the_rest_import()
    {
        var a = NewVault();
        AddScriptPackage(a, "app", "1.0", source: null, exe: true);
        var missing = Path.Combine(_tmp, "khong-co.exe");
        var r = await Importer(a).ImportFilesAsync([missing, Signed("vendor-setup.exe")],
            u => u.ToDictionary(x => x.Item.Key, _ => (string?)"app"), default);
        Assert.Equal("khong-co.exe: " + Strings.IoError, r.Skipped.Single());
        Assert.Equal(1, r.Updated);
    }

    [Fact]
    public async Task Claimed_signer_on_an_unsigned_file_is_refused()
    {
        var a = NewVault();
        AddScriptPackage(a, "app", "1.0");
        AddScriptPackage(a, "b", "1.0", source: "winget:B");
        var (claimsSigner, p1) = Item(File_("s2.cmd", "y"), "2.0", signer: MsSigner);
        var (claimsSigned, p2) = Item(File_("b2.cmd", "z"), "2.0", "k2", "winget:B", "B");
        var r = await Importer(a).ImportZipAsync(Zip((claimsSigner, p1), (claimsSigned with { Unsigned = false }, p2)), NoAsk, default);
        Assert.Equal(["Vendor App 2.0: " + Strings.ImportSkipUnsigned, "B 2.0: " + Strings.ImportSkipUnsigned], r.Skipped);
        Assert.Equal(2, a.Catalog.Packages.Count);
    }

    [Fact]
    public async Task New_package_is_added_hidden_in_one_step_and_a_failed_follow_up_is_a_note()
    {
        var a = NewVault();
        var r = await new UpdateImporter(FailingInfo.Wrap(a), Ws).ImportZipAsync(Zip(Item(File_("t.cmd", "x"), "1.5", source: "winget:T", name: "Tool")),
            u => u.ToDictionary(x => x.Item.Key, _ => (string?)null), default);
        var p = Versions(a, "tool").Single();
        Assert.True(p.Hidden);
        Assert.Null(p.UpdateSource);
        Assert.Equal(1, r.Added);
        Assert.Empty(r.Skipped);
        Assert.Equal("Tool 1.5: mất kết nối", r.Notes.Single());
        Assert.Equal("Tool 1.5 — " + Strings.ImportUnverified, r.Unverified.Single());     // the version itself was written
    }

    [Fact]
    public async Task A_new_installer_technology_takes_the_detected_type_and_switches()
    {
        var a = NewVault();
        var inst = File_("setup-1.0.exe", "MZ fake");
        var d = new PackageDraft("app", "Vendor App", "1.0", InstallerType.Exe, inst, InstallerKindDetector.SilentArgsFor(InstallerKind.Inno), null, 900,
            new DetectRule(null, UpdateImporter.AutoRegex("Vendor App")), new(), new(), null, null, null, 300, new(), null, Kind: InstallerKind.Inno);
        var e = a.AddPackage(PackageSource.Create(d, Path.Combine(_tmp, "src-inno")));
        a.UpdatePackageInfo("app", "1.0", e with { UpdateSource = Src });
        var r = await Importer(a).ImportZipAsync(Zip(Item(File_("app-2.0.msi", "not really an msi"), "2.0")), NoAsk, default);
        Assert.Equal(1, r.Updated);
        var n = Versions(a, "app").Single(p => p.Version == "2.0");
        Assert.Equal(InstallerType.Msi, n.InstallerType);
        Assert.Equal(InstallerKind.Msi, n.Kind);
        Assert.Equal("", n.SilentArgs);
        Assert.Null(n.Detect.ProductCode);
    }

    [Fact]
    public async Task The_same_signed_program_picked_again_is_paired_without_asking()
    {
        var a = NewVault();
        var calls = 0;
        await Importer(a).ImportFilesAsync([Signed("vendor-setup.exe")], u => { calls++; return u.ToDictionary(x => x.Item.Key, _ => (string?)null); }, default);
        var r = await Importer(a).ImportFilesAsync([Signed("vendor-setup.exe")], u => { calls++; return new Dictionary<string, string?>(); }, default);
        Assert.Equal(1, calls);
        Assert.EndsWith(Strings.ImportSkipSame, r.Skipped.Single());
        Assert.Equal(MsSigner, a.Catalog.Packages.Single().Signer);
    }

    [Fact]
    public async Task Files_with_one_name_get_their_own_keys_and_an_unanswered_item_is_skipped()
    {
        var a = NewVault();
        IReadOnlyList<Unmapped>? seen = null;
        var r = await Importer(a).ImportFilesAsync([File_("tool.cmd", "a"), File_("tool.cmd", "b")],
            u => { seen = u; return new Dictionary<string, string?>(); }, default);
        Assert.Equal(["tool.cmd", "tool.cmd (2)"], seen!.Select(u => u.Item.Key));
        Assert.Equal(["tool: " + Strings.ImportSkipUnmapped, "tool: " + Strings.ImportSkipUnmapped], r.Skipped);
        Assert.Empty(a.Catalog.Packages);
    }

    [Fact]
    public async Task A_bare_file_without_a_version_is_skipped_without_a_double_space()
    {
        var a = NewVault();
        var r = await Importer(a).ImportFilesAsync([File_("tool.cmd", "a")], u => u.ToDictionary(x => x.Item.Key, _ => (string?)null), default);
        Assert.Equal("tool: " + Strings.ImportSkipNoVersion, r.Skipped.Single());
    }

    [Fact]
    public async Task A_new_zip_package_installs_under_program_files()
    {
        var a = NewVault();
        var zipFile = Path.Combine(_tmp, "zt.zip");
        using (var z = System.IO.Compression.ZipFile.Open(zipFile, System.IO.Compression.ZipArchiveMode.Create))
            using (var w = new StreamWriter(z.CreateEntry("a.txt").Open())) w.Write("hi");
        var r = await Importer(a).ImportZipAsync(Zip(Item(zipFile, "1.0", source: "winget:Z", name: "Zip Tool")),
            u => u.ToDictionary(x => x.Item.Key, _ => (string?)null), default);
        Assert.Equal(1, r.Added);
        Assert.Equal(@"%ProgramFiles%\Zip Tool", a.Catalog.Packages.Single().TargetDir);
    }

    [Fact]
    public void Summary_text_matches_the_strings()
    {
        var r = new ImportReport(2, 1, ["Vendor App 2.0: đã có trong kho"], [], []);
        Assert.Equal("Đã cập nhật 2 phần mềm, thêm 1 phần mềm mới (đang ẩn — bật Hiện sau khi cài thử), bỏ qua 1: Vendor App 2.0: đã có trong kho",
            r.Summary());
        Assert.Equal("Đã cập nhật 0 phần mềm", new ImportReport(0, 0, [], [], []).Summary());
    }
}
