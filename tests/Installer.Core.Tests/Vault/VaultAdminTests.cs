using System.Security.Cryptography;
using Installer.Core.Model;
using Installer.Core.Tests.TestData;
using Installer.Core.Vault;

namespace Installer.Core.Tests.Vault;

public class VaultAdminTests : IDisposable
{
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "SI_test_" + Guid.NewGuid().ToString("N"));
    static readonly DateTimeOffset T0 = new(2026, 11, 10, 9, 0, 0, TimeSpan.Zero);

    public VaultAdminTests() => Directory.CreateDirectory(_tmp);
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }

    (string root, VaultSession s, VaultAdmin a) NewVault()
    {
        var root = Path.Combine(_tmp, "Kho Dự án");
        VaultStore.Create(root, "admin", "pw-1");
        var s = VaultStore.Open(root).Unlock("admin", "pw-1", T0);
        return (root, s, new VaultAdmin(s));
    }

    [Fact]
    public void Script_extensions_validated_and_scripts_zipped()
    {
        var (_, _, a) = NewVault();
        string Mk(string pre) => SamplePackage.Create(_tmp, manifestOverride: "{ \"id\": \"s\", \"name\": \"S\", \"version\": \"1.0\", \"installer_type\": \"exe\", \"installer_file\": \"setup.exe\", \"pre_script\": \"" + pre + "\" }");
        var bad = Mk("evil.exe");
        Directory.CreateDirectory(Path.Combine(bad, "scripts"));
        File.WriteAllText(Path.Combine(bad, "scripts", "evil.exe"), "x");
        Assert.Contains("pre_script", Assert.Throws<InvalidDataException>(() => a.AddPackage(bad)).Message);

        var good = Mk("pre.cmd");
        Directory.CreateDirectory(Path.Combine(good, "scripts"));
        File.WriteAllText(Path.Combine(good, "scripts", "pre.cmd"), "@exit /b 0");
        var e = a.AddPackage(good);
        Assert.Equal("pre.cmd", e.PreScript);
        Assert.Equal(600, e.ScriptTimeoutSec);
    }

    [Fact]
    public void Script_contents_are_kept_in_the_catalog_and_survive_a_metadata_edit()
    {
        var (root, _, a) = NewVault();
        var src = SamplePackage.Create(_tmp, manifestOverride: "{ \"id\": \"st\", \"name\": \"S\", \"version\": \"1.0\", \"installer_type\": \"exe\", \"installer_file\": \"setup.exe\", \"post_script\": \"sau-cai.cmd\", \"uninstall_script\": \"go-cai.cmd\" }");
        Directory.CreateDirectory(Path.Combine(src, "scripts"));
        File.WriteAllText(Path.Combine(src, "scripts", "sau-cai.cmd"), "@echo off\r\nreg add HKCU\\Software\\X /f");
        File.WriteAllText(Path.Combine(src, "scripts", "go-cai.cmd"), "@exit /b 0");
        var e = a.AddPackage(src);
        Assert.Equal(new ScriptTexts(null, null, "@echo off\r\nreg add HKCU\\Software\\X /f", "@exit /b 0"), e.Scripts);

        var reopened = VaultStore.Open(root).Unlock("admin", "pw-1", T0);
        var p = reopened.Catalog.Packages.Single(x => x.Id == "st");
        Assert.Equal("@exit /b 0", p.Scripts!.Uninstall);   // persisted in the encrypted catalog

        var edited = new VaultAdmin(reopened).UpdatePackageInfo("st", "1.0", p with { Name = "Đổi tên", Scripts = null });
        Assert.Equal(e.Scripts, edited.Scripts);           // a metadata-only edit can never drop them
    }

    [Fact]
    public void Install_order_comes_from_the_manifest_and_survives_an_update_that_does_not_name_it()
    {
        var (_, _, a) = NewVault();
        string Mk(string ver, string? order) => SamplePackage.Create(_tmp, manifestOverride: "{ \"id\": \"rt\", \"name\": \"RT\", \"version\": \"" + ver + "\", \"installer_type\": \"exe\", \"installer_file\": \"setup.exe\"" + (order is null ? "" : ", \"install_order\": \"" + order + "\"") + " }");
        Assert.Equal(InstallOrder.First, a.AddPackage(Mk("1.0", "first")).Order);
        Assert.Equal(InstallOrder.First, a.UpdatePackage("rt", Mk("2.0", null), keepOld: false).Order);   // hand-written manifest: kept
        Assert.Equal(InstallOrder.Last, a.UpdatePackage("rt", Mk("3.0", "last"), keepOld: false).Order);  // named: wins
        Assert.Equal(InstallOrder.Normal, a.AddPackage(SamplePackage.Create(_tmp, id: "khac")).Order);   // default
    }

    [Fact]
    public void Install_queue_puts_first_before_normal_before_last_and_keeps_order_within_a_level()
    {
        PackageEntry P(string id, InstallOrder o) => new(id, id, "1", InstallerType.Exe, "a.exe", "", null, 60, new DetectRule(null, null),
            new(), new(), new(), "b", "s", "k", Order: o);
        var picked = new[] { P("chrome", InstallOrder.Normal), P("vgca", InstallOrder.Last), P("net", InstallOrder.First),
                             P("unikey", InstallOrder.Normal), P("bit4id", InstallOrder.First) };
        Assert.Equal(new[] { "net", "bit4id", "chrome", "unikey", "vgca" }, InstallQueue.Sort(picked, p => p).Select(p => p.Id));
    }

    [Fact]
    public void Script_package_keeps_its_main_script_text()
    {
        var (_, _, a) = NewVault();
        var src = SamplePackage.Create(_tmp, manifestOverride: "{ \"id\": \"sp\", \"name\": \"S\", \"version\": \"1.0\", \"installer_type\": \"script\", \"installer_file\": \"cai.ps1\" }");
        Directory.CreateDirectory(Path.Combine(src, "scripts"));
        File.WriteAllText(Path.Combine(src, "scripts", "cai.ps1"), "Write-Output 1");
        Assert.Equal("Write-Output 1", a.AddPackage(src).Scripts!.Installer);
    }

    [Fact]
    public void Script_name_with_cmd_metacharacters_rejected()
    {
        var (_, _, a) = NewVault();
        var src = SamplePackage.Create(_tmp, manifestOverride: "{ \"id\": \"s3\", \"name\": \"S\", \"version\": \"1.0\", \"installer_type\": \"exe\", \"installer_file\": \"setup.exe\", \"post_script\": \"a&b.cmd\" }");
        Directory.CreateDirectory(Path.Combine(src, "scripts"));
        File.WriteAllText(Path.Combine(src, "scripts", "a&b.cmd"), "@exit /b 0");
        Assert.Contains("post_script", Assert.Throws<InvalidDataException>(() => a.AddPackage(src)).Message);
    }

    [Fact]
    public void Script_type_requires_installer_file_in_scripts_folder()
    {
        var (_, _, a) = NewVault();
        var src = SamplePackage.Create(_tmp, manifestOverride: "{ \"id\": \"s2\", \"name\": \"S\", \"version\": \"1.0\", \"installer_type\": \"script\", \"installer_file\": \"setup.exe\" }");
        Assert.Throws<InvalidDataException>(() => a.AddPackage(src)); // setup.exe is in installer\, not scripts\
    }

    string Blob(string root, PackageEntry e) => Path.Combine(root, "vault", "packages", e.BlobFile);

    [Fact]
    public void Msi_silent_args_with_switches_rejected()
    {
        var (_, _, a) = NewVault();
        var src = SamplePackage.Create(_tmp, manifestOverride: """
            { "id": "m", "name": "M", "version": "1.0", "installer_type": "msi", "installer_file": "setup.exe", "silent_args": "/qn /norestart" }
            """);
        var ex = Assert.Throws<InvalidDataException>(() => a.AddPackage(src));
        Assert.Contains("silent_args", ex.Message);
    }

    [Fact]
    public void AddPackage_writes_blob_docs_and_bumps_version()
    {
        var (root, s, a) = NewVault();
        var e = a.AddPackage(SamplePackage.Create(_tmp));
        Assert.Equal(1, s.Catalog.Version);
        Assert.Matches(@"^[0-9a-f]{32}\.pkg\.enc$", e.BlobFile); // reveals neither the software nor its version
        Assert.True(File.Exists(Blob(root, e)));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Blob(root, e)))).ToLowerInvariant(), e.Sha256);
        var docFile = PackageBuilder.DocFileFor(e, root, "HuongDan.docx");
        Assert.True(File.Exists(docFile));
        Assert.Matches(@"^[0-9a-f]{32}\.enc$", Path.GetFileName(docFile));
        Assert.DoesNotContain(Directory.GetFiles(Path.Combine(root, "vault"), "*", SearchOption.AllDirectories),
            f => f.Contains("demo", StringComparison.OrdinalIgnoreCase) || f.Contains("HuongDan", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(new[] { "HuongDan.docx" }, e.Docs);
        Assert.Equal(1800, e.TimeoutSec);
        var s2 = VaultStore.Open(root).Unlock("admin", "pw-1", T0);
        Assert.Equal(1, s2.Catalog.Version);
        Assert.Single(s2.Catalog.Packages);
        Assert.Equal(e.Sha256, s2.Catalog.Packages[0].Sha256);
        Assert.Empty(Directory.GetFiles(Path.Combine(root, "vault"), "*.tmp"));
    }

    [Fact]
    public void AddPackage_missing_installer_file_throws_with_field_name()
    {
        var (_, _, a) = NewVault();
        var ex = Assert.Throws<InvalidDataException>(() => a.AddPackage(SamplePackage.Create(_tmp, withInstaller: false)));
        Assert.Contains("installer_file", ex.Message);
        var bad = SamplePackage.Create(_tmp, manifestOverride: "{ \"id\": \"x\", \"name\": \"n\", \"version\": \"1\", \"installer_file\": \"setup.exe\" }");
        Assert.Contains("installer_type", Assert.Throws<InvalidDataException>(() => a.AddPackage(bad)).Message);
    }

    [Fact]
    public void AddPackage_duplicate_id_version_throws()
    {
        var (root, s, a) = NewVault();
        a.AddPackage(SamplePackage.Create(_tmp));
        Assert.Throws<Installer.Core.Errors.UserMessageException>(() => a.AddPackage(SamplePackage.Create(_tmp)));
        Assert.Equal(1, s.Catalog.Version);
        Assert.Single(Directory.GetFiles(Path.Combine(root, "vault", "packages")));
    }

    [Fact]
    public void UpdatePackage_keepOld_false_removes_old_blob()
    {
        var (root, s, a) = NewVault();
        var v1 = a.AddPackage(SamplePackage.Create(_tmp, version: "1.0"));
        var v2 = a.UpdatePackage("demo", SamplePackage.Create(_tmp, version: "2.0"), keepOld: false);
        Assert.False(File.Exists(Blob(root, v1)));
        Assert.True(File.Exists(Blob(root, v2)));
        Assert.False(Directory.Exists(PackageBuilder.DocsDirFor(v1, root)));
        Assert.Equal(new[] { "2.0" }, s.Catalog.Packages.Select(p => p.Version));
    }

    [Fact]
    public void UpdatePackage_keepOld_true_keeps_both_versions()
    {
        var (root, s, a) = NewVault();
        var v1 = a.AddPackage(SamplePackage.Create(_tmp, version: "1.0"));
        var v2 = a.UpdatePackage("demo", SamplePackage.Create(_tmp, version: "2.0"), keepOld: true);
        Assert.True(File.Exists(Blob(root, v1)));
        Assert.True(File.Exists(Blob(root, v2)));
        Assert.Equal(2, s.Catalog.Packages.Count);
    }

    [Fact]
    public void RemovePackage_deletes_blob_and_docs()
    {
        var (root, s, a) = NewVault();
        var e = a.AddPackage(SamplePackage.Create(_tmp));
        a.RemovePackage("demo", null);
        Assert.False(File.Exists(Blob(root, e)));
        Assert.False(Directory.Exists(PackageBuilder.DocsDirFor(e, root)));
        Assert.Empty(s.Catalog.Packages);
        Assert.Equal(2, s.Catalog.Version);
        Assert.Throws<Installer.Core.Errors.UserMessageException>(() => a.RemovePackage("demo", null));
    }

    [Fact]
    public void User_role_cannot_construct_VaultAdmin()
    {
        var (root, _, a) = NewVault();
        a.AddUser("bob", "pw-b", UserRole.User);
        var bob = VaultStore.Open(root).Unlock("bob", "pw-b", T0);
        Assert.Throws<NotAdminException>(() => new VaultAdmin(bob));
    }

    [Fact]
    public void Added_user_can_unlock_and_is_not_admin()
    {
        var (root, _, a) = NewVault();
        a.AddUser("bob", "pw-b", UserRole.User);
        Assert.Throws<Installer.Core.Errors.UserMessageException>(() => a.AddUser("BOB", "x", UserRole.User));
        var bob = VaultStore.Open(root).Unlock("bob", "pw-b", T0);
        Assert.False(bob.IsAdmin);
        a.SetPassword("bob", "pw-new");
        var store = VaultStore.Open(root);
        Assert.Throws<BadCredentialsException>(() => store.Unlock("bob", "pw-b", T0));
        Assert.False(store.Unlock("bob", "pw-new", T0).IsAdmin);
    }

    [Fact]
    public void Admin_changing_own_password_keeps_admin_and_drops_the_old_password()
    {
        var (root, _, a) = NewVault();
        a.SetPassword("admin", "Mat-khau-moi-2026");
        var store = VaultStore.Open(root);
        Assert.Throws<BadCredentialsException>(() => store.Unlock("admin", "pw-1", T0));
        var s = VaultStore.Open(root).Unlock("admin", "Mat-khau-moi-2026", T0);
        Assert.True(s.IsAdmin);
        new VaultAdmin(s).AddPackage(SamplePackage.Create(_tmp));      // still signs the catalog
    }

    [Fact]
    public void Added_admin_can_sign()
    {
        var (root, _, a) = NewVault();
        a.AddUser("boss", "pw-b", UserRole.Admin);
        var boss = VaultStore.Open(root).Unlock("boss", "pw-b", T0);
        Assert.True(boss.IsAdmin);
        new VaultAdmin(boss).AddPackage(SamplePackage.Create(_tmp));
        a.AddUser("bob", "pw-b", UserRole.User);
        var bob = VaultStore.Open(root).Unlock("bob", "pw-b", T0);
        Assert.False(bob.IsAdmin);
        Assert.Single(bob.Catalog.Packages);
    }

    [Fact]
    public void Cannot_remove_last_admin()
    {
        var (root, _, a) = NewVault();
        a.AddUser("bob", "pw-b", UserRole.User);
        Assert.Throws<Installer.Core.Errors.UserMessageException>(() => a.RemoveUser("admin"));
        a.RemoveUser("bob");
        Assert.Single(VaultStore.Open(root).Meta.Users);
    }

    bool HashOk(string root, PackageEntry e) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Blob(root, e)))).ToLowerInvariant() == e.Sha256;

    [Fact]
    public void Same_version_update_keeps_working_package_and_cleans_old_files()
    {
        var (root, s, a) = NewVault();
        var v1 = a.AddPackage(SamplePackage.Create(_tmp));
        var v1b = a.UpdatePackage("demo", SamplePackage.Create(_tmp), keepOld: false);
        Assert.NotEqual(v1.BlobFile, v1b.BlobFile);
        Assert.False(File.Exists(Blob(root, v1)));
        Assert.False(Directory.Exists(PackageBuilder.DocsDirFor(v1, root)));
        Assert.True(HashOk(root, v1b));
        Assert.Single(s.Catalog.Packages);
        Assert.Single(Directory.GetFiles(Path.Combine(root, "vault", "packages")));
    }

    [Fact]
    public void Colliding_ids_do_not_overwrite_each_other()
    {
        var (root, s, a) = NewVault();
        var p1 = a.AddPackage(SamplePackage.Create(_tmp, id: "a-b", version: "c"));
        var p2 = a.AddPackage(SamplePackage.Create(_tmp, id: "a", version: "b-c"));
        Assert.NotEqual(p1.BlobFile, p2.BlobFile);
        Assert.True(HashOk(root, p1));
        Assert.True(HashOk(root, p2));
        a.RemovePackage("a", null);
        Assert.True(HashOk(root, p1));
        Assert.True(Directory.Exists(PackageBuilder.DocsDirFor(p1, root)));
    }

    [Fact]
    public void Failed_build_leaves_existing_package_intact()
    {
        var (root, s, a) = NewVault();
        var v1 = a.AddPackage(SamplePackage.Create(_tmp));
        Assert.Throws<InvalidDataException>(() =>
            a.UpdatePackage("demo", SamplePackage.Create(_tmp, withInstaller: false), keepOld: false));
        Assert.True(HashOk(root, v1));
        Assert.True(Directory.Exists(PackageBuilder.DocsDirFor(v1, root)));
        Assert.Single(Directory.GetFiles(Path.Combine(root, "vault", "packages")));
        Assert.Equal(1, s.Catalog.Version);
    }

    (byte[] enc, byte[] sig) NewerCatalog(VaultSession s)
    {
        var newer = s.Catalog with { Version = s.Catalog.Version + 1 };
        var enc = Installer.Core.Crypto.PackageCrypto.EncryptBytes(
            System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(newer, Json.Options), s.VaultKey);
        return (enc, Installer.Core.Crypto.CatalogSigner.Sign(enc, s.SigningPrivateKey!));
    }

    [Fact]
    public void Open_completes_commit_when_crash_between_moves()
    {
        var (root, s, a) = NewVault();
        a.AddPackage(SamplePackage.Create(_tmp));
        var (enc, sig) = NewerCatalog(s);
        var dir = Path.Combine(root, "vault");
        File.WriteAllBytes(Path.Combine(dir, "catalog.json.enc"), enc);   // live enc = new, live sig = old
        File.WriteAllBytes(Path.Combine(dir, "catalog.sig.tmp"), sig);
        var s2 = VaultStore.Open(root).Unlock("admin", "pw-1", T0);
        Assert.Equal(2, s2.Catalog.Version);
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
    }

    [Fact]
    public void Open_discards_tmp_pair_when_live_pair_valid()
    {
        var (root, s, a) = NewVault();
        a.AddPackage(SamplePackage.Create(_tmp));
        var (enc, sig) = NewerCatalog(s);
        var dir = Path.Combine(root, "vault");
        File.WriteAllBytes(Path.Combine(dir, "catalog.json.enc.tmp"), enc);
        File.WriteAllBytes(Path.Combine(dir, "catalog.sig.tmp"), sig);
        var s2 = VaultStore.Open(root).Unlock("admin", "pw-1", T0);
        Assert.Equal(1, s2.Catalog.Version);
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
    }

    [Fact]
    public void Commit_pending_keeps_new_blob()
    {
        var (root, s, a) = NewVault();
        var sigPath = Path.Combine(root, "vault", "catalog.sig");
        File.SetAttributes(sigPath, FileAttributes.ReadOnly);
        try
        {
            var src = SamplePackage.Create(_tmp);
            Assert.Throws<CatalogCommitPendingException>(() => a.AddPackage(src));
            Assert.Single(Directory.GetFiles(Path.Combine(root, "vault", "packages")));
        }
        finally { File.SetAttributes(sigPath, FileAttributes.Normal); }
        var s2 = VaultStore.Open(root).Unlock("admin", "pw-1", T0);
        var e = Assert.Single(s2.Catalog.Packages);
        Assert.True(HashOk(root, e));
    }

    [Fact]
    public void Open_discards_invalid_tmp_pair()
    {
        var (root, s, a) = NewVault();
        a.AddPackage(SamplePackage.Create(_tmp));
        var dir = Path.Combine(root, "vault");
        File.WriteAllBytes(Path.Combine(dir, "catalog.json.enc.tmp"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(dir, "catalog.sig.tmp"), new byte[64]);
        var s2 = VaultStore.Open(root).Unlock("admin", "pw-1", T0);
        Assert.Equal(1, s2.Catalog.Version);
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
    }

    [Theory]
    [InlineData("INSTALLDIR=\"C:\\My -x\" ALLUSERS=1", true)]
    [InlineData("TARGET=\"D:\\Dự án /qn\"", true)]
    [InlineData("ALLUSERS=1 /qn", false)]
    [InlineData("-quiet", false)]
    public void Msi_silent_args_quote_aware(string args, bool ok)
    {
        var (_, _, a) = NewVault();
        var m = new { id = "m", name = "M", version = "1.0", installer_type = "msi", installer_file = "setup.exe", silent_args = args };
        var src = SamplePackage.Create(_tmp, manifestOverride: System.Text.Json.JsonSerializer.Serialize(m));
        if (ok) a.AddPackage(src);
        else Assert.Throws<InvalidDataException>(() => a.AddPackage(src));
    }

    [Fact]
    public void Role_changes_with_a_password_reset_and_the_admin_keeps_their_own_rights()
    {
        var (root, _, a) = NewVault();
        a.AddUser("bob", "pw-b", UserRole.User);
        a.SetPassword("bob", "pw-b2", UserRole.Admin);
        Assert.True(VaultStore.Open(root).Unlock("bob", "pw-b2", T0).IsAdmin);
        a.SetPassword("bob", "pw-b3", UserRole.User);
        Assert.False(VaultStore.Open(root).Unlock("bob", "pw-b3", T0).IsAdmin);
        Assert.Throws<Installer.Core.Errors.UserMessageException>(() => a.SetPassword("admin", "x", UserRole.User));
    }

    [Fact]
    public void Any_account_changes_its_own_password_only_with_the_current_one()
    {
        var (root, _, a) = NewVault();
        a.AddUser("bob", "pw-b", UserRole.User);
        var bob = VaultStore.Open(root).Unlock("bob", "pw-b", T0);
        Assert.Throws<BadCredentialsException>(() => bob.Store.ChangeOwnPassword(bob, "sai", "pw-new", T0));
        bob.Store.ChangeOwnPassword(bob, "pw-b", "pw-new", T0);
        Assert.Throws<BadCredentialsException>(() => VaultStore.Open(root).Unlock("bob", "pw-b", T0));
        Assert.False(VaultStore.Open(root).Unlock("bob", "pw-new", T0).IsAdmin);

        var admin = VaultStore.Open(root).Unlock("admin", "pw-1", T0);
        admin.Store.ChangeOwnPassword(admin, "pw-1", "pw-admin-2", T0);
        Assert.True(VaultStore.Open(root).Unlock("admin", "pw-admin-2", T0).IsAdmin);   // still holds the signing key
    }
}
