using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Installer.App.ViewModels;
using Installer.Core;
using Installer.Core.Install;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Scanning;
using Installer.Core.Server;
using Installer.Core.Vault;

namespace Installer.App.Tests;

public sealed class VaultTemplateFixture : IDisposable
{
    public string Template { get; } = Path.Combine(Path.GetTempPath(), "SI_admtpl_" + Guid.NewGuid().ToString("N"), "Kho Dự án");
    public VaultTemplateFixture() => VaultStore.Create(Template, "admin", "pw-1234");
    public void Dispose() { try { Directory.Delete(Path.GetDirectoryName(Template)!, true); } catch { } }
}

public class AdminViewModelTests : IClassFixture<VaultTemplateFixture>, IDisposable
{
    static readonly DateTimeOffset T0 = new(2026, 11, 10, 9, 0, 0, TimeSpan.Zero);
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "SI_admtest_" + Guid.NewGuid().ToString("N"));
    readonly string _root;
    readonly string _logs;
    readonly string _fallback;
    bool _denied;

    public AdminViewModelTests(VaultTemplateFixture fx)
    {
        _root = Path.Combine(_tmp, "Kho Dự án");
        _logs = Path.Combine(_root, "logs");
        _fallback = Path.Combine(_tmp, "fallback");
        CopyDir(fx.Template, _root);
    }

    public void Dispose()
    {
        try { if (_denied) RestoreAcl(); } catch { }
        try { Directory.Delete(_tmp, true); } catch { }
    }

    static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src)) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)));
        foreach (var d in Directory.GetDirectories(src)) CopyDir(d, Path.Combine(dst, Path.GetFileName(d)));
    }

    static string MakePackage(string parent, string id = "demo", string version = "1.0")
    {
        var dir = Path.Combine(parent, "src_" + id + "_" + version + "_" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(Path.Combine(dir, "installer"));
        Directory.CreateDirectory(Path.Combine(dir, "docs"));
        File.WriteAllText(Path.Combine(dir, "manifest.json"), $$"""
        { "id": "{{id}}", "name": "Demo {{id}}", "version": "{{version}}",
          "installer_type": "exe", "installer_file": "setup.exe", "silent_args": "/S" }
        """, new UTF8Encoding(false));
        File.WriteAllBytes(Path.Combine(dir, "installer", "setup.exe"), Enumerable.Range(0, 3000).Select(i => (byte)i).ToArray());
        File.WriteAllText(Path.Combine(dir, "docs", "HuongDan.docx"), "huong dan");
        return dir;
    }

    Installer.Core.Install.TempWorkspace Ws() =>
        Installer.Core.Install.TempWorkspace.Create(Path.Combine(_tmp, "work"), () => false);

    VaultSession Login() => VaultStore.Open(_root).Unlock("admin", "pw-1234", T0);

    AdminViewModel Make(VaultSession s, Func<string?>? folder = null, Func<string?>? save = null,
        Func<string, bool>? confirm = null, Action? back = null, Func<string, byte[]?>? iconFromExe = null,
        Action<object>? navigate = null) =>
        new(Backend(s, iconFromExe), folder ?? (() => null), save ?? (() => null), confirm ?? (_ => true), back ?? (() => { }),
            navigate: navigate);

    FolderAdminBackend Backend(VaultSession s, Func<string, byte[]?>? iconFromExe = null) => new(s, iconFromExe, _logs, _fallback);

    void DenyWrites()
    {
        var dir = new DirectoryInfo(Path.Combine(_root, "vault"));
        var sec = dir.GetAccessControl();
        sec.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!,
            FileSystemRights.CreateFiles | FileSystemRights.WriteData, AccessControlType.Deny));
        dir.SetAccessControl(sec);
        _denied = true;
    }

    void RestoreAcl()
    {
        var dir = new DirectoryInfo(Path.Combine(_root, "vault"));
        var sec = dir.GetAccessControl();
        foreach (FileSystemAccessRule r in sec.GetAccessRules(true, false, typeof(SecurityIdentifier)))
            if (r.AccessControlType == AccessControlType.Deny) sec.RemoveAccessRule(r);
        dir.SetAccessControl(sec);
    }

    [Fact]
    public async Task Add_package_from_picked_folder_appears_in_list_and_version_bumped()
    {
        var s = Login();
        var v0 = s.Catalog.Version;
        var src = MakePackage(_tmp);
        var vm = Make(s, () => src);
        await vm.AddPackageCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);
        var row = Assert.Single(vm.Packages);
        Assert.Equal("demo", row.Id);
        Assert.Equal("1.0", row.Version);
        Assert.Equal(1, row.DocCount);
        Assert.Equal(v0 + 1, s.Catalog.Version);
        Assert.Equal("Đã thêm phần mềm Demo demo 1.0", vm.Status);
    }

    [Fact]
    public async Task Package_search_matches_name_or_id_ignoring_case_and_marks()
    {
        var s = Login();
        var vm = Make(s, () => MakePackage(_tmp));
        await vm.AddPackageCommand.ExecuteAsync(null);
        var name = Assert.Single(vm.Packages).Name;

        vm.PackageSearch = "DÉM";                                     // case and marks ignored
        Assert.Single(vm.Packages);
        vm.PackageSearch = "xyz";
        Assert.Empty(vm.Packages);
        Assert.Equal("0 / 1 phần mềm", vm.PackageCountText);
        vm.PackageSearch = "demo";                                    // the id
        Assert.Equal(name, Assert.Single(vm.Packages).Name);
        vm.ClearPackageSearchCommand.Execute(null);
        Assert.Equal(("", "1 phần mềm"), (vm.PackageSearch, vm.PackageCountText));
    }

    [Fact]
    public async Task Cancel_picker_does_nothing()
    {
        var s = Login();
        var v0 = s.Catalog.Version;
        var vm = Make(s, () => null);
        await vm.AddPackageCommand.ExecuteAsync(null);
        Assert.Empty(vm.Packages);
        Assert.Equal(v0, s.Catalog.Version);
        Assert.Null(vm.Error);
    }

    [Fact]
    public async Task Remove_last_admin_shows_error()
    {
        var vm = Make(Login());
        vm.SelectedUser = vm.Users.Single();
        await vm.RemoveUserCommand.ExecuteAsync(null);
        Assert.Equal("Không thể xóa quản trị viên cuối cùng", vm.Error);
        Assert.Single(vm.Users);
    }

    [Fact]
    public async Task Save_settings_persists_after_reopen()
    {
        var s = Login();
        var vm = Make(s);
        vm.KeywordsText = "hợp đồng\nbáo giá";
        vm.PathsText = "C:\\Dữ liệu";
        vm.MaxSecondsText = "120";
        vm.SignaturesText = "service|^Kms.*\nfile|crack\\.exe";
        await vm.SaveSettingsCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);

        var s2 = Login();
        Assert.Equal(new[] { "hợp đồng", "báo giá" }, s2.Catalog.KeywordScan.Keywords);
        Assert.Equal(new[] { "C:\\Dữ liệu" }, s2.Catalog.KeywordScan.Paths);
        Assert.Equal(120, s2.Catalog.KeywordScan.MaxSeconds);
        Assert.Equal(new[] { new CrackSignature("service", "^Kms.*"), new CrackSignature("file", "crack\\.exe") },
            s2.Catalog.CrackSignatures);
    }

    [Fact]
    public async Task Scan_token_checkboxes_round_trip_through_paths()
    {
        var vm = Make(Login());
        vm.PathsText = "C:\\Dữ liệu";
        vm.ScanDesktops = true;
        vm.ScanDataDrives = true;
        await vm.SaveSettingsCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);

        var s2 = Login();
        Assert.Equal(new[] { "C:\\Dữ liệu", "{desktop}", "{data-drives}" }, s2.Catalog.KeywordScan.Paths);
        var vm2 = Make(s2);
        Assert.True(vm2.ScanDesktops);
        Assert.False(vm2.ScanDownloads);
        Assert.True(vm2.ScanDataDrives);
        Assert.Equal("C:\\Dữ liệu", vm2.PathsText);
    }

    [Fact]
    public async Task Settings_default_signatures_save_unchanged()
    {
        var vm = Make(Login());
        vm.SignaturesText = string.Join("\n", Installer.Core.Licensing.CrackSignatureDefaults.All.Select(x => $"{x.Kind}|{x.Pattern}"));
        await vm.SaveSettingsCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);
    }

    [Fact]
    public async Task Settings_invalid_signature_line_shows_error()
    {
        var s = Login();
        var v0 = s.Catalog.Version;
        var vm = Make(s);
        vm.SignaturesText = "service|ok\nbogus|x";
        await vm.SaveSettingsCommand.ExecuteAsync(null);
        Assert.Equal("Dấu hiệu crack: dòng 2 không hợp lệ", vm.Error);
        vm.SignaturesText = "service|([unclosed";
        await vm.SaveSettingsCommand.ExecuteAsync(null);
        Assert.Equal("Dấu hiệu crack: dòng 1 không hợp lệ", vm.Error);
        vm.SignaturesText = "";
        vm.MaxSecondsText = "0";
        await vm.SaveSettingsCommand.ExecuteAsync(null);
        Assert.Equal("Số giây phải từ 1 đến 3600", vm.Error);
        Assert.Equal(v0, s.Catalog.Version);
    }

    [Fact]
    public void Readonly_vault_disables_mutations()
    {
        DenyWrites();
        var vm = Make(Login());
        Assert.True(vm.IsReadOnly);
        Assert.Equal("Kho đang ở chế độ chỉ đọc", AdminViewModel.ReadOnlyMessage);
        Assert.False(vm.AddPackageCommand.CanExecute(null));
        Assert.False(vm.UpdatePackageCommand.CanExecute(null));
        Assert.False(vm.RemovePackageCommand.CanExecute(null));
        Assert.False(vm.AddUserCommand.CanExecute(null));
        Assert.False(vm.RemoveUserCommand.CanExecute(null));
        Assert.False(vm.ResetPasswordCommand.CanExecute(null));
        Assert.False(vm.SaveSettingsCommand.CanExecute(null));
        Assert.True(vm.ExportCsvCommand.CanExecute(null));
    }

    [Fact]
    public async Task Log_groups_filter_count_and_only_failed()
    {
        var s = Login();
        var log = new EncryptedLog(_root, s.Store.Meta.VaultId, s.VaultKey, false);
        log.Append(new LogEntry(DateTimeOffset.Now, "an", "MAY-01", null, "install", "demo", "1.0", "ok", 0, null));
        log.Append(new LogEntry(DateTimeOffset.Now, "an", "MAY-01", null, "uninstall", "Zalo", null, "Failed", 1603, null));
        log.Append(new LogEntry(DateTimeOffset.Now, "binh", "MAY-02", null, "scan", null, null, "ok", null, null));
        log.Append(new LogEntry(DateTimeOffset.Now, "binh", "MAY-02", null, "driver-install", "drv-a", "1", "Failed", 2, null));
        log.Append(new LogEntry(DateTimeOffset.Now, "binh", "MAY-02", null, "app-error", null, null, "Failed", null, null));
        log.Append(new LogEntry(DateTimeOffset.Now, "binh", "MAY-02", null, "something-new", null, null, "RebootRequired", null, null));
        var vm = Make(s, save: () => Path.Combine(_tmp, "out.csv"));
        await vm.InitialLoad;
        Assert.Equal(("Tất cả 6", "Phần mềm 2", "Quét máy 1", "Máy in, máy scan 1", "Lỗi chương trình 1", "Khác 1"),
            (vm.LogGroupLabels["all"], vm.LogGroupLabels["sw"], vm.LogGroupLabels["scan"], vm.LogGroupLabels["dev"], vm.LogGroupLabels["err"], vm.LogGroupLabels["other"]));
        Assert.Equal("Xuất CSV (tất cả)…", vm.ExportLogsLabel);

        vm.LogTicks.Rows[0].IsChecked = true;
        vm.SetLogGroupCommand.Execute("sw");
        Assert.Equal(new[] { "install", "uninstall" }, vm.FilteredLogs.Select(e => e.Action).OrderBy(a => a));
        Assert.Equal(0, vm.LogTicks.TickedCount);   // changing the group drops the ticks
        Assert.Equal("Xuất CSV (phần mềm)…", vm.ExportLogsLabel);

        vm.OnlyFailedLogs = true;   // red only: RebootRequired is not a failure
        Assert.Equal("uninstall", vm.FilteredLogs.Single().Action);
        Assert.Equal(("Tất cả 3", "Khác 0"), (vm.LogGroupLabels["all"], vm.LogGroupLabels["other"]));
        vm.UserFilter = "binh";   // counts follow the other filters too
        Assert.Equal(("Tất cả 2", "Phần mềm 0"), (vm.LogGroupLabels["all"], vm.LogGroupLabels["sw"]));
    }

    [Fact]
    public async Task Export_csv_writes_file()
    {
        var s = Login();
        var log = new EncryptedLog(_root, s.Store.Meta.VaultId, s.VaultKey, false);
        log.Append(new LogEntry(DateTimeOffset.Now, "an", "MAY-01", null, "install", "demo", "1.0", "ok", 0, null));
        log.Append(new LogEntry(DateTimeOffset.Now, "binh", "MAY-02", null, "scan", null, null, "ok", null, null));
        var vm = Make(s, save: () => Path.Combine(_tmp, "out.csv"));
        await vm.InitialLoad;
        Assert.Equal(2, vm.FilteredLogs.Count);
        vm.UserFilter = "AN";
        Assert.Single(vm.FilteredLogs);
        vm.ExportCsvCommand.Execute(null);
        Assert.Null(vm.Error);
        var text = File.ReadAllText(Path.Combine(_tmp, "out.csv"));
        Assert.Contains("MAY-01", text);
        Assert.DoesNotContain("MAY-02", text);

        // Ticked lines only: clear the filter, tick the second line.
        vm.UserFilter = "";
        Assert.Equal(new[] { 1, 2 }, vm.LogTicks.Rows.Select(r => r.Stt));
        Assert.Equal((false, "Xuất CSV (tất cả)…"), (vm.LogTicks.AllChecked, vm.ExportLogsLabel));
        vm.LogTicks.Rows.Single(r => r.Entry.Hostname == "MAY-02").IsChecked = true;
        Assert.Equal(((bool?)null, "Xuất 1 dòng đã tích (CSV)…"), (vm.LogTicks.AllChecked, vm.ExportLogsLabel));
        vm.ExportCsvCommand.Execute(null);
        text = File.ReadAllText(Path.Combine(_tmp, "out.csv"));
        Assert.Contains("MAY-02", text);
        Assert.DoesNotContain("MAY-01", text);
        vm.LogTicks.AllChecked = true;
        Assert.True(vm.LogTicks.Rows.All(r => r.IsChecked));
    }

    [Fact]
    public async Task Users_role_shown_from_signing_key_not_role_field()
    {
        var s = Login();
        // Rewrite vault.meta so the Role field lies (User) while the signing key is still wrapped.
        var metaPath = Path.Combine(_root, "vault", "vault.meta");
        var meta = JsonSerializer.Deserialize<VaultMeta>(File.ReadAllBytes(metaPath), Json.Options)!;
        meta = meta with { Users = meta.Users.Select(u => u with { Role = UserRole.User }).ToList() };
        File.WriteAllBytes(metaPath, JsonSerializer.SerializeToUtf8Bytes(meta, Json.Options));
        s = Login();

        var vm = Make(s);
        Assert.Equal("Quản trị", vm.Users.Single().RoleText);
        vm.NewUsername = "an"; vm.NewPassword = "pw-an-1"; vm.NewPasswordConfirm = "pw-an-1"; vm.NewRole = UserRole.User;
        await vm.AddUserCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);
        Assert.Equal("Người dùng", vm.Users.Single(x => x.Username == "an").RoleText);
        Assert.Equal("", vm.NewPassword);
    }

    [Fact]
    public async Task Commit_pending_shows_reopen_message()
    {
        var s = Login();
        var sigPath = Path.Combine(_root, "vault", "catalog.sig");
        File.SetAttributes(sigPath, FileAttributes.ReadOnly);
        try
        {
            var src = MakePackage(_tmp);
            var vm = Make(s, () => src);
            await vm.AddPackageCommand.ExecuteAsync(null);
            Assert.Equal("Thay đổi đã ghi một phần; hãy mở lại ứng dụng để hoàn tất.", vm.Error);
        }
        finally { File.SetAttributes(sigPath, FileAttributes.Normal); }
    }

    [Fact]
    public async Task Remove_package_confirms_and_removes()
    {
        var s = Login();
        var src = MakePackage(_tmp);
        string? asked = null;
        var vm = Make(s, () => src, confirm: m => { asked = m; return true; });
        await vm.AddPackageCommand.ExecuteAsync(null);
        vm.SelectedPackage = vm.Packages.Single();
        await vm.RemovePackageCommand.ExecuteAsync(null);
        Assert.Equal("Xóa phần mềm Demo demo 1.0?", asked);
        Assert.Empty(vm.Packages);
    }

    [Fact]
    public async Task Closing_guard_blocks_only_while_install_running()
    {
        var main = new MainViewModel();
        Assert.Null(main.CloseBlockedMessage);
        var tcs = new TaskCompletionSource<InstallOutcome>();
        var pkg = new Installer.Core.Model.PackageEntry("x", "x", "1.0", Installer.Core.Model.InstallerType.Zip, "a.zip", "", null, 60,
            new Installer.Core.Model.DetectRule(null, "x"), new(), new(), new(), "b.enc", "00", "AA==");
        var inst = new QueueInstallViewModel("x", new[] { pkg }, (_, _, _) => tcs.Task, () => { });
        main.NavigateTo(inst);
        Assert.Equal("Đang cài đặt. Vui lòng đợi hoặc bấm Hủy trước khi thoát.", main.CloseBlockedMessage);
        tcs.SetResult(new(InstallStatus.Success, 0, "ok"));
        await inst.Completion;
        Assert.Null(main.CloseBlockedMessage);
    }

    [Fact]
    public void Folder_SaveUser_maps_Centre_to_user_and_refuses_Unit_and_Guest()
    {
        var b = Backend(Login());
        b.SaveUser("an", AccountRole.Centre, null, "pw-an-1");
        Assert.Equal(AccountRole.Centre, b.Users().Single(u => u.Username == "an").Role);
        Assert.False(VaultStore.Open(_root).Unlock("an", "pw-an-1", T0).IsAdmin);
        b.SaveUser("an", AccountRole.Centre, null, "pw-an-2");   // existing account: password reset
        Assert.NotNull(VaultStore.Open(_root).Unlock("an", "pw-an-2", T0));
        Assert.Throws<NotSupportedException>(() => b.SaveUser("dv", AccountRole.Unit, "A", "pw"));
        Assert.Throws<NotSupportedException>(() => b.SaveUser("kh", AccountRole.Guest, null, "pw"));
        Assert.Throws<NotSupportedException>(() => b.CreateUnitAccounts("pw"));
        Assert.Equal(Path.Combine(_root, "DuLieu", "x"), b.DuLieuDir("x"));
    }

    [Fact]
    public void Non_admin_session_cannot_open_admin()
    {
        new VaultAdmin(Login()).AddUser("an", "pw-an-1", UserRole.User);
        var user = VaultStore.Open(_root).Unlock("an", "pw-an-1", T0);
        Assert.False(user.IsAdmin);
        Assert.Throws<NotAdminException>(() => Make(user));
    }

    [Fact]
    public async Task Busy_disables_commands_during_operation()
    {
        var s = Login();
        var src = MakePackage(_tmp);
        var gate = new TaskCompletionSource();
        var entered = new TaskCompletionSource();
        // The exe-icon extractor runs inside the operation (on the worker), so it holds the operation open.
        var vm = Make(s, () => src, iconFromExe: _ => { entered.TrySetResult(); gate.Task.Wait(); return null; });
        await vm.InitialLoad;

        var op = vm.AddPackageCommand.ExecuteAsync(null);
        await entered.Task;
        Assert.False(op.IsCompleted);
        Assert.True(vm.IsBusy);
        Assert.Equal(AdminViewModel.BusyText, vm.BusyMessage);
        Assert.False(vm.AddPackageCommand.CanExecute(null));
        Assert.False(vm.BackCommand.CanExecute(null));
        Assert.False(vm.SaveSettingsCommand.CanExecute(null));
        Assert.False(vm.SaveBundleCommand.CanExecute(null));
        var main = new MainViewModel();
        main.NavigateTo(vm);
        Assert.Equal("Đang xử lý. Vui lòng đợi trước khi thoát.", main.CloseBlockedMessage);

        gate.SetResult();
        await op;
        Assert.Null(vm.Error);
        Assert.False(vm.IsBusy);
        Assert.Null(vm.BusyMessage);
        Assert.True(vm.AddPackageCommand.CanExecute(null));
        Assert.True(vm.BackCommand.CanExecute(null));
        Assert.Null(main.CloseBlockedMessage);
    }

    // ---------- Bundles ----------

    void AddPackages(VaultSession s, params (string Id, string Version)[] pkgs)
    {
        var admin = new VaultAdmin(s);
        foreach (var (id, v) in pkgs) admin.AddPackage(MakePackage(_tmp, id, v));
    }

    static BundlePickRow Row(AdminViewModel vm, string id) => vm.PickRows.Single(r => r.PackageId == id);

    [Fact]
    public async Task Admin_save_bundle_from_picker_persists_order_and_pins()
    {
        var s = Login();
        AddPackages(s, ("demo", "1.0"), ("b", "1.0"), ("b", "2.0"), ("b", "10.0"));
        string? asked = null;
        var vm = Make(s, confirm: m => { asked = m; return true; });
        Assert.Empty(vm.Bundles);
        Assert.False(vm.RemoveBundleCommand.CanExecute(null));
        Assert.Equal(new[] { "b", "demo" }, vm.PickRows.Select(r => r.PackageId));
        Assert.Equal(new[] { "Bản mới nhất", "10.0", "2.0", "1.0" }, Row(vm, "b").Versions);

        vm.EditId = "office";
        vm.EditName = "Văn phòng";
        vm.EditDescription = "Cho kế toán";
        Row(vm, "demo").IsSelected = true;   // ticked first -> installs first
        Row(vm, "b").IsSelected = true;
        Row(vm, "b").SelectedVersion = "2.0";
        Assert.Equal(new[] { "demo", "b" }, vm.PickRows.Select(r => r.PackageId));
        Assert.Equal(new[] { 1, 2 }, vm.PickRows.Select(r => r.Order));
        await vm.SaveBundleCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);
        Assert.Equal("Đã lưu bộ cài đặt Văn phòng", vm.Status);
        var row = Assert.Single(vm.Bundles);
        Assert.Equal(2, row.ItemCount);

        var saved = Assert.Single(Login().Catalog.Bundles!);
        Assert.Equal(("office", "Văn phòng", "Cho kế toán"), (saved.Id, saved.Name, saved.Description));
        Assert.Equal(new[] { new BundleItem("demo"), new BundleItem("b", "2.0") }, saved.Items);

        // Load then save round-trips; Lên/Xuống reorder.
        vm.NewBundleCommand.Execute(null);
        Assert.Equal("", vm.EditId);
        Assert.DoesNotContain(vm.PickRows, r => r.IsSelected);
        vm.SelectedBundle = vm.Bundles.Single();
        Assert.Equal("Cho kế toán", vm.EditDescription);
        Assert.Equal(new[] { "demo", "b" }, vm.PickRows.Where(r => r.IsSelected).Select(r => r.PackageId));
        Assert.Equal("2.0", Row(vm, "b").SelectedVersion);
        await vm.SaveBundleCommand.ExecuteAsync(null);
        Assert.Equal(saved.Items, Login().Catalog.Bundles!.Single().Items);

        Assert.Equal("Văn phòng", vm.BundleFormTitle);
        Assert.Equal(new[] { "demo", "b" }, vm.InBundle.Select(r => r.PackageId));
        Assert.DoesNotContain(vm.NotInBundle, r => r.IsSelected);
        vm.DropFromBundleCommand.Execute(Row(vm, "demo"));         // ✕ on a row, then "+ Thêm phần mềm vào bộ" puts it back last
        Assert.Equal(new[] { "b" }, vm.InBundle.Select(r => r.PackageId));
        vm.AddToBundleCommand.Execute(Row(vm, "demo"));
        Assert.Equal(new[] { "b", "demo" }, vm.InBundle.Select(r => r.PackageId));
        vm.MoveRowUpCommand.Execute(Row(vm, "demo"));             // ▲ on a row
        Assert.Equal(new[] { "demo", "b" }, vm.InBundle.Select(r => r.PackageId));

        vm.SelectedPickRow = Row(vm, "b");
        Assert.False(vm.MovePickDownCommand.CanExecute(null));
        vm.MovePickUpCommand.Execute(null);
        vm.EditName = "Văn phòng 2";
        await vm.SaveBundleCommand.ExecuteAsync(null);
        var updated = Assert.Single(Login().Catalog.Bundles!);
        Assert.Equal("Văn phòng 2", updated.Name);
        Assert.Equal(new[] { new BundleItem("b", "2.0"), new BundleItem("demo") }, updated.Items);

        vm.SelectedBundle = vm.Bundles.Single();
        Assert.True(vm.RemoveBundleCommand.CanExecute(null));
        await vm.RemoveBundleCommand.ExecuteAsync(null);
        Assert.Equal("Xóa bộ cài đặt Văn phòng 2?", asked);
        Assert.Null(vm.Error);
        Assert.Equal("Đã xóa bộ cài đặt Văn phòng 2", vm.Status);
        Assert.Empty(vm.Bundles);
        Assert.Empty(Login().Catalog.Bundles ?? new());
    }

    [Fact]
    public async Task Admin_bundle_latest_is_null_version_and_missing_pin_is_preserved()
    {
        var s = Login();
        AddPackages(s, ("demo", "1.0"), ("demo", "0.9"));
        var admin = new VaultAdmin(s);
        admin.AddBundle(new Bundle("old", "Cũ", "", new List<BundleItem> { new("demo", "0.9") }));
        admin.RemovePackage("demo", "0.9");
        var vm = Make(s);
        vm.SelectedBundle = vm.Bundles.Single();
        var demo = Row(vm, "demo");
        Assert.Equal("0.9 (không còn trong kho)", demo.SelectedVersion);
        Assert.Contains("0.9 (không còn trong kho)", demo.Versions);
        await vm.SaveBundleCommand.ExecuteAsync(null);
        Assert.Equal("Bộ cài đặt tham chiếu phần mềm không có trong kho: demo", vm.Error);
        Assert.Equal(new BundleItem("demo", "0.9"), Login().Catalog.Bundles!.Single().Items![0]);

        demo.SelectedVersion = BundlePickRow.Latest;
        await vm.SaveBundleCommand.ExecuteAsync(null);
        Assert.Null(Login().Catalog.Bundles!.Single().Items![0].Version);
    }

    [Fact]
    public async Task Admin_bundle_validation_errors_are_shown()
    {
        var s = Login();
        AddPackages(s, ("demo", "1.0"));
        var v0 = s.Catalog.Version;
        var vm = Make(s);
        vm.EditId = "office";
        vm.EditName = "Văn phòng";
        await vm.SaveBundleCommand.ExecuteAsync(null);
        Assert.Equal("Bộ cài đặt không có phần mềm nào", vm.Error);
        Assert.Equal(v0, s.Catalog.Version);
        Assert.Empty(vm.Bundles);
    }

    // ---------- Scan history / logs ----------

    static ScanReport ScanOf(string host, DateTimeOffset at) => new(at,
        new HardwareInfo(host, "Dell", "Opti", "SN-" + host, new(), new(), new(), new()),
        new NetworkHistory(new(), true),
        new Installer.Core.Licensing.LicenseInfo("Windows", "Pro", Installer.Core.Licensing.LicenseChannel.Retail, true, null, null,
            Installer.Core.Licensing.LicenseVerdict.Genuine, new()),
        new Installer.Core.Licensing.LicenseInfo("Office", null, Installer.Core.Licensing.LicenseChannel.Unknown, null, null, null,
            Installer.Core.Licensing.LicenseVerdict.NotInstalled, new()),
        new KeywordScanResult(new(), false, false));

    static LogEntry ScanLog(string host, DateTimeOffset at) =>
        new(at, "an", host, "SN-" + host, "scan", null, null, "ok", null, "x",
            JsonSerializer.Serialize(ScanOf(host, at), Json.Options));

    [Fact]
    public async Task Scan_history_lists_filters_pages_and_opens_report()
    {
        var s = Login();
        var log = new EncryptedLog(_root, s.Store.Meta.VaultId, s.VaultKey, false);
        var day = new DateTimeOffset(new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Local));
        for (var i = 0; i < 203; i++) log.Append(ScanLog("MAY-01", day.AddMinutes(i)));
        var may2a = day.AddDays(4); // 05/11 local
        log.Append(ScanLog("MAY-02", may2a));
        log.Append(ScanLog("MAY-02", day.AddDays(6)));
        log.Append(new LogEntry(day, "an", "MAY-03", null, "install", "demo", "1.0", "ok", 0, null));

        var nav = new List<object>();
        var vm = Make(s, navigate: nav.Add);
        await vm.InitialLoad;
        Assert.Equal(205, vm.HistoryCount);
        Assert.Equal(200, vm.HistoryPage.Count);
        Assert.Equal("Trang 1/2", vm.PageText);
        Assert.Equal("MAY-02", vm.HistoryPage[0].Item.Hostname); // newest first
        Assert.False(vm.PrevPageCommand.CanExecute(null));
        Assert.True(vm.NextPageCommand.CanExecute(null));
        vm.NextPageCommand.Execute(null);
        Assert.Equal("Trang 2/2", vm.PageText);
        Assert.Equal(5, vm.HistoryPage.Count);
        Assert.False(vm.NextPageCommand.CanExecute(null));
        Assert.True(vm.PrevPageCommand.CanExecute(null));

        // The Log tab's filters do not touch the history.
        vm.MachineFilter = "không có";
        vm.FromDate = vm.ToDate = new DateTime(2000, 1, 1);
        Assert.Empty(vm.FilteredLogs);
        Assert.Equal(205, vm.HistoryCount);
        Assert.Equal("Trang 2/2", vm.PageText);

        vm.HistoryMachineFilter = "may-02";
        Assert.Equal("Trang 1/1", vm.PageText);
        Assert.Equal(2, vm.HistoryPage.Count);
        vm.HistoryFrom = new DateTime(2026, 11, 5);
        vm.HistoryTo = new DateTime(2026, 11, 5);
        var row = Assert.Single(vm.HistoryPage);
        Assert.Equal(may2a, row.Item.Ts);
        vm.HistoryMachineFilter = "không có";
        Assert.Empty(vm.HistoryPage);
        Assert.Equal("Trang 1/1", vm.PageText);
        Assert.False(vm.NextPageCommand.CanExecute(null));
        vm.HistoryMachineFilter = "MAY-02";

        vm.SelectedTabIndex = AdminViewModel.HistoryTabIndex;
        vm.OpenScanCommand.Execute(row.Item);
        var report = Assert.IsType<ScanReportViewModel>(Assert.Single(nav));
        Assert.True(report.IsReadOnly);
        Assert.Same(row.Item.Report, report.Report);
        Assert.Equal("Lịch sử quét — MAY-02 — " + may2a.ToLocalTime().ToString("dd/MM/yyyy HH:mm",
            System.Globalization.CultureInfo.InvariantCulture), report.Title);
        report.ContinueCommand.Execute(null);
        Assert.Same(vm, nav[1]);
        Assert.Equal(AdminViewModel.HistoryTabIndex, vm.SelectedTabIndex);
    }

    [Fact]
    public async Task History_filter_resets_to_page_1()
    {
        var s = Login();
        var log = new EncryptedLog(_root, s.Store.Meta.VaultId, s.VaultKey, false);
        var day = new DateTimeOffset(new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Local));
        for (var i = 0; i < 410; i++) log.Append(ScanLog(i < 300 ? "MAY-A" : "MAY-B", day.AddMinutes(i)));
        var vm = Make(s);
        await vm.InitialLoad;
        Assert.Equal(410, vm.HistoryCount);
        Assert.Equal("Trang 1/3", vm.PageText);
        vm.NextPageCommand.Execute(null);
        Assert.Equal("Trang 2/3", vm.PageText);
        vm.HistoryMachineFilter = "may-a"; // 300 matches: still two pages
        Assert.Equal(300, vm.HistoryCount);
        Assert.Equal("Trang 1/2", vm.PageText);
        Assert.Equal(200, vm.HistoryPage.Count);
        Assert.False(vm.PrevPageCommand.CanExecute(null));
    }

    [Fact]
    public async Task LoadLogsAsync_failure_sets_error_and_clears_busy()
    {
        var s = Login();
        Directory.CreateDirectory(_logs);
        var dir = new DirectoryInfo(_logs);
        var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        var sec = dir.GetAccessControl();
        sec.AddAccessRule(rule);
        dir.SetAccessControl(sec);
        try
        {
            var vm = Make(s);
            await vm.InitialLoad;
            Assert.Equal(Installer.Core.Strings.AccessDenied, vm.Error);
            Assert.False(vm.IsLoadingLogs);
            Assert.False(vm.IsBusy);
            Assert.Empty(vm.FilteredLogs);
            Assert.Empty(vm.HistoryPage);
            Assert.True(vm.LoadLogsCommand.CanExecute(null));
        }
        finally
        {
            sec = dir.GetAccessControl();
            sec.RemoveAccessRule(rule);
            dir.SetAccessControl(sec);
        }
    }

    [Fact]
    public async Task Logs_load_async_and_clear_error_on_success()
    {
        var s = Login();
        var vm = Make(s);
        await vm.InitialLoad;
        Assert.Empty(vm.FilteredLogs);
        Assert.Empty(vm.HistoryPage);
        Assert.Equal("Trang 1/1", vm.PageText);

        var log = new EncryptedLog(_root, s.Store.Meta.VaultId, s.VaultKey, false);
        log.Append(new LogEntry(DateTimeOffset.Now, "an", "MAY-01", null, "install", "demo", "1.0", "ok", 0, null));
        log.Append(ScanLog("MAY-01", DateTimeOffset.Now));
        vm.Error = "lỗi cũ";
        await vm.LoadLogsCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);
        Assert.False(vm.IsLoadingLogs);
        Assert.Equal(2, vm.FilteredLogs.Count);
        Assert.Single(vm.HistoryPage);
    }

    [Fact]
    public void Update_and_remove_need_selection()
    {
        var vm = Make(Login());
        Assert.False(vm.UpdatePackageCommand.CanExecute(null));
        Assert.False(vm.RemovePackageCommand.CanExecute(null));
        Assert.False(vm.RemoveUserCommand.CanExecute(null));
        Assert.False(vm.ResetPasswordCommand.CanExecute(null));
        vm.SelectedUser = vm.Users.Single();
        Assert.True(vm.RemoveUserCommand.CanExecute(null));
        Assert.True(vm.ResetPasswordCommand.CanExecute(null));
    }

    [Fact]
    public async Task Editor_add_saves_into_vault_and_returns_to_the_packages_tab()
    {
        var picked = Path.Combine(_tmp, "Bản cài");
        Directory.CreateDirectory(picked);
        var setup = Path.Combine(picked, "setup.exe");
        File.WriteAllBytes(setup, new byte[2000]);
        var extra = Path.Combine(picked, "config.ini");
        File.WriteAllText(extra, "k=v");
        object? current = null;
        var vm = new AdminViewModel(Backend(Login()), () => null, () => null, _ => true, () => { },
            o => current = o, () => setup, () => new[] { extra }, Ws);
        vm.SelectedTabIndex = 2;

        vm.NewPackageCommand.Execute(null);
        var ed = Assert.IsType<PackageEditorViewModel>(current);
        Assert.Equal(0, vm.SelectedTabIndex);
        ed.PickInstallerCommand.Execute(null);
        ed.Name = "Công cụ"; ed.Id = "congcu"; ed.Version = "2.1";
        ed.AddExtraFilesCommand.Execute(null);
        await ed.SaveCommand.ExecuteAsync(null);

        Assert.Null(ed.Error);
        Assert.Same(vm, current);
        Assert.Equal("Đã thêm phần mềm Công cụ 2.1", vm.Status);
        var row = Assert.Single(vm.Packages);
        Assert.Equal(("congcu", "2.1"), (row.Id, row.Version));

        // Saving the same id+version again fails inside the editor, which stays open.
        vm.NewPackageCommand.Execute(null);
        var ed2 = Assert.IsType<PackageEditorViewModel>(current);
        ed2.PickInstallerCommand.Execute(null);
        ed2.Name = "Công cụ"; ed2.Id = "congcu"; ed2.Version = "2.1";
        await ed2.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Phần mềm congcu phiên bản 2.1 đã tồn tại", ed2.Error);
        Assert.Same(ed2, current);
    }

    [Fact]
    public void Edit_opens_the_editor_prefilled_and_cancel_returns()
    {
        var s = Login();
        new VaultAdmin(s).AddPackage(MakePackage(_tmp, "demo", "1.0"));
        object? current = null;
        var vm = new AdminViewModel(Backend(s), () => null, () => null, _ => true, () => { },
            o => current = o, () => null, Array.Empty<string>);
        vm.SelectedPackage = vm.Packages.Single();
        vm.EditPackageCommand.Execute(null);
        var ed = Assert.IsType<PackageEditorViewModel>(current);
        Assert.Equal(("demo", "Demo demo", "1.0", "/S"), (ed.Id, ed.Name, ed.Version, ed.SilentArgs));
        ed.CancelCommand.Execute(null);
        Assert.Same(vm, current);
    }

    [Fact]
    public async Task Editor_edit_passes_KeepOld_and_keeps_icon_and_post_actions()
    {
        var s = Login();
        var src = MakePackage(_tmp, "demo", "1.0");
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 9, 9 };
        File.WriteAllBytes(Path.Combine(src, "icon.png"), png);
        var mf = Path.Combine(src, "manifest.json");
        File.WriteAllText(mf, File.ReadAllText(mf).TrimEnd().TrimEnd('}') +
            ", \"post_actions\": [ { \"type\": \"copy\", \"src\": \"a.ini\", \"dst\": \"C:/a.ini\" } ] }");
        new VaultAdmin(s).AddPackage(src);
        var setup = Path.Combine(_tmp, "setup.exe");
        File.WriteAllBytes(setup, new byte[1500]);
        object? current = null;
        var vm = new AdminViewModel(Backend(s), () => null, () => null, _ => true, () => { },
            o => current = o, () => setup, Array.Empty<string>, Ws);
        vm.SelectedPackage = vm.Packages.Single();
        vm.EditPackageCommand.Execute(null);
        var ed = Assert.IsType<PackageEditorViewModel>(current);
        ed.PickInstallerCommand.Execute(null);
        ed.Version = "2.0";
        ed.KeepOld = true;
        await ed.SaveCommand.ExecuteAsync(null);

        Assert.Null(ed.Error);
        Assert.Equal(new[] { "1.0", "2.0" }, vm.Packages.Select(p => p.Version).OrderBy(v => v));
        var v2 = s.Catalog.Packages.Single(p => p.Version == "2.0");
        Assert.Equal(Convert.ToBase64String(png), v2.IconPngB64);
        Assert.Equal("a.ini", Assert.Single(v2.PostActions).Src);
    }

    [Fact]
    public async Task Editor_metadata_only_edit_keeps_the_blob_and_a_replaced_extra_repacks()
    {
        var s = Login();
        var src = MakePackage(_tmp, "demo", "1.0");
        File.WriteAllText(Path.Combine(src, "installer", "b.txt"), "old-b");
        File.WriteAllText(Path.Combine(src, "installer", "a.ini"), "old-a");
        var before = new VaultAdmin(s).AddPackage(src);
        var newA = Path.Combine(_tmp, "a.ini");
        File.WriteAllText(newA, "new-a");
        string? pick = null;
        object? current = null;
        var vm = new AdminViewModel(Backend(s), () => null, () => null, _ => true, () => { },
            o => current = o, () => pick, Array.Empty<string>, Ws);
        vm.SelectedPackage = vm.Packages.Single();
        vm.EditPackageCommand.Execute(null);
        var ed = Assert.IsType<PackageEditorViewModel>(current);
        ed.SilentArgs = "/VERYSILENT";
        await ed.SaveCommand.ExecuteAsync(null);
        Assert.Null(ed.Error);
        var after = Assert.Single(s.Catalog.Packages);
        Assert.Equal((before.BlobFile, before.Sha256, "/VERYSILENT"), (after.BlobFile, after.Sha256, after.SilentArgs));

        vm.SelectedPackage = vm.Packages.Single();
        vm.EditPackageCommand.Execute(null);
        ed = Assert.IsType<PackageEditorViewModel>(current);
        pick = newA;
        ed.ExistingFiles.Single(r => r.Name == "a.ini").ReplaceCommand.Execute(null);
        await ed.SaveCommand.ExecuteAsync(null);
        Assert.Null(ed.Error);
        var repacked = Assert.Single(s.Catalog.Packages);
        Assert.NotEqual(before.BlobFile, repacked.BlobFile);
        Assert.Equal(new[] { "a.ini", "b.txt" }, repacked.Extras);
        Assert.Equal("/VERYSILENT", repacked.SilentArgs);
    }

    [Fact]
    public async Task Hien_box_hides_and_shows_a_package_on_the_install_list()
    {
        var s = Login();
        var src = MakePackage(_tmp);
        var vm = Make(s, () => src);
        await vm.AddPackageCommand.ExecuteAsync(null);
        Assert.True(Assert.Single(vm.Packages).Visible);

        await vm.ToggleVisibleCommand.ExecuteAsync(vm.Packages[0]);
        Assert.True(Assert.Single(s.Catalog.Packages).Hidden);
        Assert.False(Assert.Single(vm.Packages).Visible);
        Assert.Equal("Đã ẩn Demo demo 1.0 khỏi danh sách cài", vm.Status);

        await vm.ToggleVisibleCommand.ExecuteAsync(vm.Packages[0]);
        Assert.False(Assert.Single(s.Catalog.Packages).Hidden);

        // Ticked packages are hidden/shown together.
        Assert.Equal((1, false), (vm.Packages[0].Stt, vm.HideTickedCommand.CanExecute(null)));
        vm.PackageTicks.AllChecked = true;
        Assert.Equal("Ẩn 1 gói đã tích", vm.HideTickedLabel);
        await vm.HideTickedCommand.ExecuteAsync(null);
        Assert.Equal(("Đã ẩn 1 gói khỏi danh sách cài", true), (vm.Status, Assert.Single(s.Catalog.Packages).Hidden));
        Assert.False(vm.Packages[0].IsChecked);                 // the list is rebuilt
        vm.Packages[0].IsChecked = true;
        await vm.ShowTickedCommand.ExecuteAsync(null);
        Assert.False(Assert.Single(s.Catalog.Packages).Hidden);
    }

    [Theory]
    [InlineData("install", "chrome", "157.0", "Success", null, "Cài", "chrome 157.0", "✓ Thành công", "ok")]
    [InlineData("install", "libre", "26.8", "Failed", 1603, "Cài", "libre 26.8", "✕ Lỗi 1603", "bad")]
    [InlineData("uninstall", "tv", "15.8", "RebootRequired", 3010, "Gỡ", "tv 15.8", "Cần khởi động lại", "warn")]
    [InlineData("scan", null, null, "ok", null, "Quét", "—", "✓ Thành công", "ok")]
    [InlineData("rename", null, null, "ok", null, "Đổi tên máy", "—", "✓ Thành công", "ok")]
    [InlineData("key", "chrome", "157.0", "ok", null, "Lấy khóa gói", "chrome 157.0", "✓ Thành công", "ok")]
    [InlineData("install", "x", "1", "Timeout", null, "Cài", "x 1", "✕ Quá thời gian", "bad")]
    public void A_log_line_reads_in_Vietnamese_with_its_result_kind(string action, string? id, string? ver, string status, int? code,
        string actionText, string package, string statusText, string kind)
    {
        var row = new LogRow(new Installer.Core.Logging.LogEntry(DateTimeOffset.Now, "nv01", "PC", null, action, id, ver, status, code, null));
        Assert.Equal((actionText, package, statusText, kind), (row.ActionText, row.PackageText, row.StatusText, row.StatusKind));
    }

    [Fact]
    public void A_failed_log_line_gets_a_plain_label_and_how_to_fix_it()
    {
        var row = new LogRow(new Installer.Core.Logging.LogEntry(DateTimeOffset.Now, "nv01", "PC", null, "install", "unikey", "4.6.2", "Failed", null,
            Installer.Core.Strings.IoError + "; System.IO.IOException: The process cannot access the file 'C:\\Program Files\\UniKey\\UniKeyNT.exe' because it is being used by another process."));
        Assert.Equal("✕ File đang mở", row.StatusText);
        Assert.StartsWith("1. Tắt unikey đang chạy", row.FixText);
        Assert.Contains("góc dưới cùng bên tay phải (mũi tên ^ lên)", row.FixText);
        Assert.Null(new LogRow(new Installer.Core.Logging.LogEntry(DateTimeOffset.Now, "nv01", "PC", null, "install", "x", "1", "Success", 0, null)).FixText);
        Assert.Null(new LogRow(new Installer.Core.Logging.LogEntry(DateTimeOffset.Now, "nv01", "PC", null, "scan", null, null, "ok", null, null)).FixText);
    }

    [Fact]
    public async Task Add_to_bundle_dialog_lists_the_software_not_in_the_bundle_with_its_details()
    {
        var s = Login();
        var src = MakePackage(_tmp);
        var vm = Make(s, () => src);
        await vm.AddPackageCommand.ExecuteAsync(null);
        vm.NewBundleCommand.Execute(null);

        AddToBundleViewModel? seen = null;
        vm.ShowDialog = d =>
        {
            seen = (AddToBundleViewModel)d;
            Assert.Equal(("Demo demo", "demo", "1.0", "EXE"), (seen.Rows[0].Name, seen.Rows[0].Id, seen.Rows[0].Version, seen.Rows[0].TypeText));
            Assert.Equal(("Thêm phần mềm", false), (seen.ConfirmLabel, seen.ConfirmCommand.CanExecute(null)));
            seen.Rows[0].IsChecked = true;
            Assert.Equal("Thêm 1 phần mềm", seen.ConfirmLabel);
            return true;
        };
        vm.OpenAddToBundleCommand.Execute(null);
        Assert.NotNull(seen);
        Assert.Equal(new[] { "demo" }, vm.InBundle.Select(r => r.PackageId));

        vm.ShowDialog = d => { Assert.Empty(((AddToBundleViewModel)d).Rows); return false; };   // nothing left to add
        vm.OpenAddToBundleCommand.Execute(null);
    }

    static Installer.Core.Updates.UpdateItem Item(string key, string name, string version, string? signer) =>
        new(key, Installer.Core.Updates.UpdateSources.Manual, name, null, version, key, "00", signer, signer is null, "Exe", null, null, null);

    [Fact]
    public async Task Change_signer_saves_every_version_logs_and_a_later_editor_save_keeps_it()
    {
        var s = Login();
        var adm = new VaultAdmin(s);
        adm.AddPackage(MakePackage(_tmp, "demo", "1.0"));
        adm.UpdatePackage("demo", MakePackage(_tmp, "demo", "2.0"), keepOld: true);
        var signed = typeof(object).Assembly.Location;   // read only, never run
        var ms = Installer.Core.Platform.Authenticode.Read(signed)!.Name;
        var logs = new List<(string, string, string)>();
        object? current = null;
        var vm = new AdminViewModel(Backend(s), () => null, () => null, _ => true, () => { }, o => current = o, () => null, Array.Empty<string>)
        {
            PickInstallerFile = () => signed,
            Log = (a, p, d) => logs.Add((a, p.Id, d)),
            ShowDialog = o =>
            {
                var d = Assert.IsType<ChangeSignerViewModel>(o);
                d.PickCommand.Execute(null);
                d.Verified = true;
                Assert.True(d.ConfirmCommand.CanExecute(null));
                return true;
            },
        };
        vm.SelectedPackage = vm.Packages.Single(p => p.Version == "1.0");
        vm.EditPackageCommand.Execute(null);
        var ed = Assert.IsType<PackageEditorViewModel>(current);
        Assert.Equal("Hãng ký số: " + Strings.ImportUnverified, ed.SignerText);

        await ed.ChangeSignerCommand.ExecuteAsync(null);

        Assert.Null(ed.Error);
        Assert.Equal("Hãng ký số: " + ms, ed.SignerText);
        Assert.All(s.Catalog.Packages, p => Assert.Equal(ms, p.Signer));
        Assert.Equal(("signer-change", "demo", $"Đổi hãng ký: {Strings.ImportUnverified} → {ms}"), logs.Single());

        await ed.SaveCommand.ExecuteAsync(null);   // the editor's own save does not put the old signer back
        Assert.Null(vm.Error);
        Assert.All(s.Catalog.Packages, p => Assert.Equal(ms, p.Signer));
    }

    [Fact]
    public async Task Change_signer_shows_and_logs_the_newest_versions_signer_when_an_older_version_is_open()
    {
        var s = Login();
        var adm = new VaultAdmin(s);
        adm.AddPackage(MakePackage(_tmp, "demo", "1.0"));
        var v2 = adm.UpdatePackage("demo", MakePackage(_tmp, "demo", "2.0"), keepOld: true);
        adm.UpdatePackageInfo("demo", "2.0", v2 with { Signer = "CN=A" });
        var signed = typeof(object).Assembly.Location;
        var ms = Installer.Core.Platform.Authenticode.Read(signed)!.Name;
        var logs = new List<string>();
        string? shown = null;
        object? current = null;
        var vm = new AdminViewModel(Backend(s), () => null, () => null, _ => true, () => { }, o => current = o, () => null, Array.Empty<string>)
        {
            PickInstallerFile = () => signed,
            Log = (_, _, d) => logs.Add(d),
            ShowDialog = o =>
            {
                var d = Assert.IsType<ChangeSignerViewModel>(o);
                shown = d.CurrentText;
                d.PickCommand.Execute(null);
                d.Verified = true;
                return true;
            },
        };
        vm.SelectedPackage = vm.Packages.Single(p => p.Version == "1.0");
        vm.EditPackageCommand.Execute(null);
        var ed = Assert.IsType<PackageEditorViewModel>(current);
        Assert.Equal("Hãng ký số: " + Strings.ImportUnverified, ed.SignerText);   // the open version's own value

        await ed.ChangeSignerCommand.ExecuteAsync(null);

        Assert.Equal("Hãng ký hiện tại: CN=A", shown);
        Assert.Equal($"Đổi hãng ký: CN=A → {ms}", logs.Single());
        Assert.All(s.Catalog.Packages, p => Assert.Equal(ms, p.Signer));
    }

    [Fact]
    public async Task Import_runs_the_importer_and_shows_the_summary()
    {
        var vm = Make(Login());
        vm.PickUpdateFiles = () => new[] { @"D:\Cập nhật\CapNhat-20261209.zip", @"D:\Cập nhật\tool.exe", @"D:\Cập nhật\app.msi" };
        string? zip = null; IReadOnlyList<string>? files = null;
        vm.ImportZip = (z, _) => { zip = z; return Task.FromResult(new Installer.Core.Updates.ImportReport(2, 0, new() { "A 1.0: đã có trong kho" }, new(), new())); };
        vm.ImportFiles = (f, _) => { files = f; return Task.FromResult(new Installer.Core.Updates.ImportReport(0, 1, new(),
            new() { "B 2.0: lỗi ghi" }, new() { "Tool 1.5 — " + Strings.ImportUnverified })); };

        await vm.ImportUpdatesCommand.ExecuteAsync(null);

        Assert.Null(vm.Error);
        Assert.Equal(@"D:\Cập nhật\CapNhat-20261209.zip", zip);
        Assert.Equal(new[] { @"D:\Cập nhật\tool.exe", @"D:\Cập nhật\app.msi" }, files);
        Assert.Equal(new Installer.Core.Updates.ImportReport(2, 1, new() { "A 1.0: đã có trong kho" }, new(), new()).Summary()
            + "\nLưu ý: B 2.0: lỗi ghi; Tool 1.5 — chưa xác minh được hãng", vm.Status);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task Mapping_dialog_defaults_to_the_suggestion_and_new_package()
    {
        var s = Login();
        var vm = Make(s, () => MakePackage(_tmp));
        await vm.AddPackageCommand.ExecuteAsync(null);
        vm.PickUpdateFiles = () => new[] { @"D:\a.exe", @"D:\b.exe", @"D:\c.exe" };
        IReadOnlyDictionary<string, string?>? answer = null;
        vm.ImportFiles = (_, map) =>
        {
            answer = map(new Installer.Core.Updates.Unmapped[]
            {
                new(Item("a.exe", "Demo", "2.0", "Vendor"), "demo"),
                new(Item("b.exe", "Mới", "1.0", null), null),
                new(Item("c.exe", "Bỏ", "1.0", "Vendor"), null),
            });
            return Task.FromResult(new Installer.Core.Updates.ImportReport(1, 1, new(), new(), new()));
        };
        vm.ShowDialog = d =>
        {
            var m = Assert.IsType<ImportMappingViewModel>(d);
            Assert.Equal(new[] { 1, 2, 3 }, m.Rows.Select(r => r.Stt));
            Assert.True(m.Rows.All(r => r.IsChecked));
            Assert.Equal(true, m.AllChecked);
            Assert.Equal("demo", m.Rows[0].Choice.Id);
            Assert.Null(m.Rows[1].Choice.Id);
            Assert.Equal(ImportMappingViewModel.NewPackage, m.Rows[1].Choice.Label);
            Assert.Equal((Strings.ImportUnverified, true), (m.Rows[1].SignerText, m.Rows[1].IsUnsigned));
            Assert.Equal(("Vendor", false), (m.Rows[0].SignerText, m.Rows[0].IsUnsigned));
            Assert.Contains(m.Choices, c => c.Id == "demo");
            m.Rows[2].IsChecked = false;   // an unticked row is skipped
            m.ConfirmCommand.Execute(null);
            return true;
        };

        await vm.ImportUpdatesCommand.ExecuteAsync(null);

        Assert.Equal(new Dictionary<string, string?> { ["a.exe"] = "demo", ["b.exe"] = null }, answer);

        // Hủy imports nothing and shows no error.
        vm.ShowDialog = _ => false;
        await vm.ImportUpdatesCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);
        Assert.Null(vm.Status);
    }

    [Fact]
    public async Task Cancelling_one_zip_dialog_still_imports_the_other_picked_files()
    {
        var vm = Make(Login());
        vm.PickUpdateFiles = () => new[] { @"D:\a.zip", @"D:\b.zip", @"D:\tool.exe" };
        var dialogs = 0;
        vm.ShowDialog = d => { ((ImportMappingViewModel)d).ConfirmCommand.Execute(null); return ++dialogs > 1; };   // Hủy on the first only
        var unmapped = new Installer.Core.Updates.Unmapped[] { new(Item("x.exe", "X", "1.0", "V"), null) };
        vm.ImportZip = (z, map) => { map(unmapped); return Task.FromResult(new Installer.Core.Updates.ImportReport(1, 0, new(), new(), new())); };
        vm.ImportFiles = (_, _) => Task.FromResult(new Installer.Core.Updates.ImportReport(0, 1, new(), new(), new()));

        await vm.ImportUpdatesCommand.ExecuteAsync(null);

        Assert.Null(vm.Error);
        Assert.Equal(new Installer.Core.Updates.ImportReport(1, 1, new(), new(), new()).Summary(), vm.Status);   // b.zip + tool.exe
    }

    [Fact]
    public async Task A_cancellation_that_is_not_Huy_shows_an_error()
    {
        var vm = Make(Login());
        vm.PickUpdateFiles = () => new[] { @"D:\tool.exe" };
        vm.ImportFiles = (_, _) => throw new OperationCanceledException();

        await vm.ImportUpdatesCommand.ExecuteAsync(null);

        Assert.NotNull(vm.Error);
        Assert.Null(vm.Status);
    }

    [Fact]
    public void Side_menu_install_from_admin_goes_back_through_admin_so_the_list_is_rebuilt()
    {
        var called = false;
        var vm = Make(Login(), back: () => called = true);
        var main = new MainViewModel();
        main.NavigateTo(vm);
        main.GoHomeCommand.Execute(null);
        Assert.True(called);                                     // Back rebuilds the software list from the edited catalog
    }

    [Fact]
    public async Task Ticked_packages_are_summarised_and_removed_together_and_a_row_opens_its_editor()
    {
        var s = Login();
        var src = MakePackage(_tmp);
        var vm = Make(s, () => src);
        await vm.AddPackageCommand.ExecuteAsync(null);
        Assert.Equal(("1 phần mềm", false), (vm.PackageCountText, vm.HasTickedPackages));
        Assert.Equal("EXE", vm.Packages[0].TypeText);

        await vm.ToggleVisibleCommand.ExecuteAsync(vm.Packages[0]);    // hidden packages are counted and marked
        Assert.Equal("1 phần mềm · 1 đang ẩn", vm.PackageCountText);
        Assert.EndsWith("đang ẩn khỏi danh sách cài", vm.Packages[0].Subtitle);

        Assert.Equal((true, "Lấy biểu tượng cho 1 phần mềm"), (vm.HasMissingIcons, vm.FillIconsLabel));   // shown only while some lack one
        Assert.False(vm.UpdatePackageCommand.CanExecute(null));
        vm.Packages[0].IsChecked = true;
        Assert.Equal((true, true), (vm.OneTickedPackage, vm.UpdatePackageCommand.CanExecute(null)));   // update from folder: exactly one ticked
        Assert.Equal((true, "Đã chọn 1 phần mềm: Demo demo", "Xóa 1 gói"), (vm.HasTickedPackages, vm.TickedPackagesText, vm.RemoveTickedLabel));
        await vm.RemoveTickedCommand.ExecuteAsync(null);
        Assert.Empty(s.Catalog.Packages);
        Assert.Equal("Đã xóa 1 phần mềm", vm.Status);
    }

    [Fact]
    public async Task Security_settings_save_and_reload()
    {
        var s = Login();
        var vm = Make(s);
        vm.MaxSecondsText = "60";
        vm.DisableBitLocker = true;
        vm.RequireSecureBoot = true;
        vm.SecureBootMessage = "Tắt Secure Boot giúp cài driver nội bộ.";
        await vm.SaveSettingsCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);
        Assert.True(s.Catalog.DisableBitLocker);
        vm.DisableIpv6 = true; await vm.SaveSettingsCommand.ExecuteAsync(null); Assert.True(s.Catalog.DisableIpv6);
        Assert.Equal((true, "Tắt Secure Boot giúp cài driver nội bộ."), (s.Catalog.SecureBoot!.Require, s.Catalog.SecureBoot.Message));

        var vm2 = Make(s);
        Assert.True(vm2.DisableBitLocker);
        Assert.True(vm2.RequireSecureBoot);
        Assert.Equal("Tắt Secure Boot giúp cài driver nội bộ.", vm2.SecureBootMessage);
    }

    [Fact]
    public async Task Blank_secure_boot_message_stores_null()
    {
        var s = Login();
        var vm = Make(s);
        vm.MaxSecondsText = "60";
        vm.SecureBootMessage = "   ";
        await vm.SaveSettingsCommand.ExecuteAsync(null);
        Assert.Null(s.Catalog.SecureBoot!.Message);
    }

    [Fact]
    public async Task Approval_by_unit_counts_each_unit_and_approves_only_the_ticked_units()
    {
        var s = Login();
        new VaultAdmin(s).UpdateUnits(new List<string> { "KeToan", "ThanhBa" });
        MasterDb.For(s).Save(new[]
        {
            new SystemMachine("KeToan", "KT-01", "S1 | AA-AA-AA-AA-AA-01 | D1", "Dell"),
            new SystemMachine("KeToan", "KT-02", "S2 | AA-AA-AA-AA-AA-02 | D2", "Dell"),
            new SystemMachine("ThanhBa", "TB-01", "S3 | AA-AA-AA-AA-AA-03 | D3", "Dell"),
        });
        AppendScan(s, "KT-01", "KeToan", "S1", "AA:AA:AA:AA:AA:01", "D1");       // matches
        AppendScan(s, "KT-09", "KeToan", "S9", "AA:AA:AA:AA:AA:09", "D9");       // new in KeToan
        AppendScan(s, "TB-01", "KeToan", "S3", "AA:AA:AA:AA:AA:03", "D3");       // moved ThanhBa → KeToan
        AppendScan(s, "TB-07", "ThanhBa", "S7", "AA:AA:AA:AA:AA:07", "D7");      // new in ThanhBa
        AppendScan(s, "X-01", "", "S8", "AA:AA:AA:AA:AA:08", "D8");              // no unit
        var dir = Path.Combine(_tmp, "units"); Directory.CreateDirectory(dir);
        var vm = Mv(s, dir, showDialog: d => { if (d is SetUnitViewModel su) { su.Unit = "thanh ba"; su.SaveCommand.Execute(null); return su.Result != null; } return false; });
        await vm.LoadCommand.ExecuteAsync(null);

        Assert.True(vm.IsUnitView);
        Assert.DoesNotContain(vm.PendingImport, r => r.IsChecked);                // nothing ticked at first
        var rows = vm.VisibleUnits.ToDictionary(r => r.Name);
        Assert.Equal(new[] { MasterDataViewModel.NoUnitText, "KeToan", "ThanhBa" }, vm.VisibleUnits.Select(r => r.Name));
        Assert.Equal((2, 1, 1, 1, 1), (rows["KeToan"].Master, rows["KeToan"].Seen, rows["KeToan"].Unseen, rows["KeToan"].New, rows["KeToan"].Changed));
        Assert.Equal((1, 1, 1, 0), (rows["ThanhBa"].Master, rows["ThanhBa"].Seen, rows["ThanhBa"].New, rows["ThanhBa"].Changed));
        Assert.False(rows[MasterDataViewModel.NoUnitText].CanTick);               // needs a unit first
        Assert.Equal(("1", "3", "1", "1"), (vm.MatchedText, vm.NewText, vm.ChangedText, vm.UnseenText));
        Assert.False(vm.ApproveUnitsCommand.CanExecute(null));

        rows["KeToan"].IsChecked = true;
        Assert.Equal("Đưa 2 máy của 1 đơn vị lên Dữ liệu tổng", vm.ApproveUnitsLabel);
        await vm.ApproveUnitsCommand.ExecuteAsync(null);
        var master = MasterDb.For(s).Read();
        Assert.Equal(("KeToan", "KeToan"), (master.Single(m => m.Hostname == "TB-01").Unit, master.Single(m => m.Hostname == "KT-09").Unit));
        Assert.DoesNotContain(master, m => m.Hostname == "TB-07");                // ThanhBa was not ticked

        // the machine without a unit: "Đặt đơn vị…" opens Từng máy on it, then one unit for the ticked machines
        vm.ShowUnitCommand.Execute(vm.VisibleUnits.Single(r => r.Blank));
        Assert.False(vm.IsUnitView);
        var x = Assert.Single(vm.VisiblePending);
        Assert.Equal((1, "Máy mới", "Thêm (chưa có đơn vị)"), (x.Stt, x.Pill, x.Action));
        x.IsChecked = true;
        vm.SetUnitCommand.Execute(null);
        Assert.Equal(("ThanhBa", "Thêm vào ThanhBa"), (x.Unit, x.Action));
        Assert.Equal(2, vm.VisibleUnits.Single(r => r.Name == "ThanhBa").New);
    }

    [Fact]
    public void Master_data_box_sorts_by_a_clicked_column_and_reverses_on_a_second_click()
    {
        var vm = new MasterDataViewModel(new[] { new SystemMachine("B", "PC-2", "S2", "HP"), new SystemMachine("A", "PC-3", "S3", "Dell"), new SystemMachine("C", "PC-1", "S1", "Asus") }, _ => null);
        vm.SortByCommand.Execute("unit");
        Assert.Equal("Đơn vị ▲", vm.UnitHeader);
        Assert.Equal(new[] { "A", "B", "C" }, vm.Rows.Select(r => r.Machine.Unit));
        vm.SortByCommand.Execute("unit");
        Assert.Equal(new[] { "C", "B", "A" }, vm.Rows.Select(r => r.Machine.Unit));
        Assert.Equal(new[] { 1, 2, 3 }, vm.Rows.Select(r => r.Stt));               // numbered as shown
        vm.SortByCommand.Execute("host");
        Assert.Equal(("Đơn vị", "Máy ▲"), (vm.UnitHeader, vm.HostHeader));
        Assert.Equal(new[] { "PC-1", "PC-2", "PC-3" }, vm.Rows.Select(r => r.Machine.Hostname));
    }

    MachinesViewModel Mv(VaultSession s, string dir, Func<string?>? pickFile = null, Func<string, string?>? pickSaveAs = null,
        Func<object, bool>? showDialog = null) =>
        new(new FileMachineData(s, dir, _logs, _fallback), s.Username, s.IsAdmin, s.Catalog.Units ?? new List<string>(),
            s.IsAdmin ? units => { try { new VaultAdmin(s).UpdateUnits(units); return null; } catch (Exception ex) { return Installer.Core.Errors.ErrorText.ForUser(ex); } } : null,
            pickFile ?? (() => null), pickSaveAs ?? (_ => null), _ => true, () => { }, showDialog, () => new DateTime(2026, 11, 26));

    void AppendScan(VaultSession s, string host, string unit, string serial, string mac, string disk)
    {
        var log = new Installer.Core.Logging.EncryptedLog(_root, s.Store.Meta.VaultId, s.VaultKey, false, _fallback);
        var lic = new Installer.Core.Licensing.LicenseInfo("Windows", "Pro", Installer.Core.Licensing.LicenseChannel.Retail, true, null, null, Installer.Core.Licensing.LicenseVerdict.Genuine, new());
        var hw = new Installer.Core.Scanning.HardwareInfo(host, "Dell", null, serial,
            new() { new Installer.Core.Scanning.DiskInfo("SSD", disk, "SCSI") },
            new() { new Installer.Core.Scanning.NicInfo("E", mac, @"PCI\1") }, new(), new());
        var r = new Installer.Core.Scanning.ScanReport(DateTimeOffset.Now, hw, new(new(), true), lic, lic, new(new(), false, false), Unit: unit);
        log.Append(new Installer.Core.Logging.LogEntry(DateTimeOffset.Now, "admin", host, serial, "scan", null, null, "ok", null, null,
            System.Text.Json.JsonSerializer.Serialize(r, Installer.Core.Model.Json.Options)));
        // Like AppServices.LogScan: the short line of the sổ máy quét too.
        ScanBook.Append(_logs, s.Store.Meta.VaultId, s.VaultKey, new[] { ScanBookEntry.From(DateTimeOffset.Now, "admin", r) });
    }

    [Fact]
    public async Task First_sighting_waits_for_approval_then_joins_the_master_and_exports()
    {
        var s = Login();
        AppendScan(s, "PTH-KT-01", "KeToan", "ADF4122", "FC:9D:05:25:A9:CB", "ASDFKJ232KJ4");
        var masterDir = Path.Combine(_tmp, "soft"); Directory.CreateDirectory(masterDir);
        string? saved = null;
        var vm = Mv(s, masterDir, pickSaveAs: _ => { saved = Path.Combine(_tmp, "out.csv"); return saved; });
        await vm.LoadCommand.ExecuteAsync(null);

        var row = Assert.Single(vm.MachineRows);
        Assert.Equal(("PTH-KT-01", Installer.Core.Scanning.SystemStatus.NotOnSystem, "Dell"), (row.Hostname, row.Status, row.Maker));
        Assert.Empty(MasterDb.For(s).Read());
        var p = Assert.Single(vm.PendingImport);                    // waits in Chờ duyệt, unit from the scan
        Assert.Equal(("Quét", "KeToan", "Dell", true), (p.Source, p.Unit, p.Maker, p.IsOk));   // no unit list: any unit passes

        vm.ExportMachineReportCommand.Execute(null);
        Assert.Contains("Chưa có trong hệ thống", File.ReadAllText(saved!));
        Assert.Contains(",Hãng,", File.ReadAllText(saved!));

        string? badge = null;   // what the side panel shows: it follows the approval at once
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MachinesViewModel.PendingCountText)) badge = vm.PendingCountText; };
        vm.AllPendingChecked = true;   // nothing is ticked at first
        await vm.ApprovePendingCommand.ExecuteAsync(null);
        Assert.Equal(vm.PendingImport.Count.ToString(), badge);
        Assert.Equal("Đã đưa 1 máy vào Dữ liệu tổng", vm.Status);
        var m = Assert.Single(MasterDb.For(s).Read());
        Assert.Equal(("KeToan", "Dell"), (m.Unit, m.Maker));
        Assert.Empty(vm.PendingImport);
        Assert.Equal(1, vm.MasterCount);
    }

    [Fact]
    public async Task What_a_scan_or_login_adds_waits_for_approval_and_a_tampered_master_is_restored_from_backup()
    {
        var s = Login();
        var db = MasterDb.For(s);
        db.Save(new[] { new SystemMachine("KeToan", null, "ADF4122") });                 // filed with the serial only
        db.Save(new[] { new SystemMachine("KeToan", null, "ADF4122"), new SystemMachine("VanThu", "PC-VT", "SERVT | |") });
        AppendScan(s, "PTH-KT-01", "KeToan", "ADF4122", "FC:9D:05:25:A9:CB", "ASDFKJ232KJ4");
        var masterDir = Path.Combine(_tmp, "soft7"); Directory.CreateDirectory(masterDir);
        MasterStore.ProposeFromLogin(db.Read(), Path.Combine(masterDir, MasterStore.PendingFileName),
            new SystemMachine("VanThu", "PC-VT", "SERVT | 11-22-33-44-55-66 |"));
        var vm = Mv(s, masterDir);
        await vm.LoadCommand.ExecuteAsync(null);

        Assert.Equal(new[] { ("Quét", "Bổ sung: + MAC, + seri ổ, + Hãng, + tên máy"), ("Đăng nhập", "Bổ sung: + MAC") },
            vm.PendingImport.Select(r => (r.Source, r.State)));
        Assert.Equal("ADF4122", db.Read()[0].Ids);                                        // nothing written before approval
        vm.AllPendingChecked = true;   // nothing is ticked at first
        await vm.ApprovePendingCommand.ExecuteAsync(null);
        Assert.Equal("Đã đưa 0 máy vào Dữ liệu tổng, bổ sung thông tin 2 máy", vm.Status);
        Assert.Equal(new[] { "ADF4122 | FC:9D:05:25:A9:CB | ASDFKJ232KJ4", "SERVT | 11-22-33-44-55-66 |" }, db.Read().Select(m => m.Ids));
        Assert.Empty(vm.PendingImport);

        // Someone edits the vault file by hand: refused, and the admin puts the last good version back.
        var enc = Path.Combine(s.Store.Root, "vault", MasterDb.FileName);
        var bytes = File.ReadAllBytes(enc); bytes[^1] ^= 1; File.WriteAllBytes(enc, bytes);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.StartsWith("Dữ liệu tổng bị sửa ngoài phần mềm", vm.MasterError);
        Assert.Matches(@"^Bản sao lưu gần nhất: .* \(2 máy\)$", vm.BackupText);
        await vm.RestoreMasterBackupCommand.ExecuteAsync(null);
        Assert.Null(vm.MasterError);
        Assert.Equal(2, db.Read().Count);
    }

    [Fact]
    public async Task A_machine_sharing_only_the_serial_is_queued_and_approved_as_a_new_machine()
    {
        var s = Login();
        var db = MasterDb.For(s);
        db.Save(new[] { new SystemMachine("KeToan", "PTH-KT-01", "OEM123 | AA-AA-AA-AA-AA-01 | DISKA", "Dell") });
        AppendScan(s, "PTH-KT-01", "KeToan", "OEM123", "AA:AA:AA:AA:AA:01", "DISKA");   // the same machine: nothing to do
        AppendScan(s, "PTH-KT-02", "KeToan", "OEM123", "BB:BB:BB:BB:BB:02", "DISKB");   // a clone with the same serial
        var masterDir = Path.Combine(_tmp, "soft8"); Directory.CreateDirectory(masterDir);
        var vm = Mv(s, masterDir);
        await vm.LoadCommand.ExecuteAsync(null);

        var p = Assert.Single(vm.PendingImport);
        Assert.Equal(("Quét", "Trùng seri máy với KeToan · PTH-KT-01", "PTH-KT-02"), (p.Source, p.State, p.Hostname));
        vm.AllPendingChecked = true;   // nothing is ticked at first
        await vm.ApprovePendingCommand.ExecuteAsync(null);
        Assert.Equal("Đã đưa 1 máy vào Dữ liệu tổng", vm.Status);
        Assert.Equal(new[] { "PTH-KT-01", "PTH-KT-02" }, db.Read().Select(m => m.Hostname));   // the first machine is untouched
    }

    [Fact]
    public async Task Admin_edits_a_pending_machine_the_edit_survives_a_reload_and_is_what_gets_approved()
    {
        var s = Login();
        AppendScan(s, "PTH-KT-01", "KeToan", "ADF4122", "FC:9D:05:25:A9:CB", "ASDFKJ232KJ4");
        var dir = Path.Combine(_tmp, "soft-edit"); Directory.CreateDirectory(dir);
        EditPendingViewModel? seen = null;
        Func<object, bool> edit = d =>
        {
            seen = Assert.IsType<EditPendingViewModel>(d);
            Assert.Equal(("PTH-KT-01", "ADF4122", "FC:9D:05:25:A9:CB", "ASDFKJ232KJ4"), (seen.Hostname, seen.Serial, seen.Mac, seen.Disk));
            seen.Serial = ""; seen.Mac = ""; seen.Disk = "";
            seen.SaveCommand.Execute(null);                       // no identifier left: refused, dialog stays open
            Assert.NotNull(seen.Error);
            seen.Hostname = "PTH-KT-09"; seen.Maker = "Dell OptiPlex 3080"; seen.Unit = "TaiChinh";
            seen.Serial = "ADF4122"; seen.Mac = "FC:9D:05:25:A9:CB"; seen.Disk = "NEWDISK1";
            seen.SaveCommand.Execute(null);
            return seen.Error is null;
        };
        var vm = Mv(s, dir, showDialog: edit);
        await vm.LoadCommand.ExecuteAsync(null);
        await vm.EditPendingCommand.ExecuteAsync(Assert.Single(vm.PendingImport));

        var row = Assert.Single(vm.PendingImport);
        Assert.Equal(("PTH-KT-09", "Dell OptiPlex 3080", "TaiChinh", true), (row.Hostname, row.Maker, row.Unit, row.Edited));
        Assert.Equal("ADF4122 | FC:9D:05:25:A9:CB | NEWDISK1", row.Ids);

        var again = Mv(s, dir);                                   // closing and reopening keeps the edit
        await again.LoadCommand.ExecuteAsync(null);
        row = Assert.Single(again.PendingImport);
        Assert.Equal(("PTH-KT-09", true), (row.Hostname, row.Edited));

        again.AllPendingChecked = true;   // nothing is ticked at first
        await again.ApprovePendingCommand.ExecuteAsync(null);
        var m = Assert.Single(MasterDb.For(s).Read());
        Assert.Equal(("TaiChinh", "PTH-KT-09", "Dell OptiPlex 3080", "ADF4122 | FC:9D:05:25:A9:CB | NEWDISK1"), (m.Unit, m.Hostname, m.Maker, m.Ids));
        Assert.Empty(again.PendingImport);
    }

    [Fact]
    public async Task Admin_clears_rows_without_a_unit_from_the_master_dialog()
    {
        // A bad import left rows with no unit (garbage read from an .xlsx as text): filter them, tick all, delete.
        var s = Login();
        var db = MasterDb.For(s);
        db.Save(new[] { new SystemMachine("KeToan", "PTH-KT-01", "S1 | AA-AA-AA-AA-AA-01 | D1"),
            new SystemMachine(null, null, "Zv�gyw�o�"), new SystemMachine("", null, "�xs�v") });
        var dir = Path.Combine(_tmp, "soft10"); Directory.CreateDirectory(dir);
        var vm = Mv(s, dir, showDialog: d =>
        {
            var m = (MasterDataViewModel)d;
            Assert.True(m.CanDelete);
            Assert.Equal(new UnitCount[] { new(MasterDataViewModel.NoUnitText, 2), new("KeToan", 1) }, m.Units);
            m.UnitFilter = MasterDataViewModel.NoUnitText;
            Assert.Equal(2, m.Rows.Count);
            m.AllChecked = true;
            Assert.Equal("Xóa 2 máy đã tích", m.DeleteLabel);
            Task.Run(() => m.DeleteCommand.ExecuteAsync(null)).GetAwaiter().GetResult();
            Assert.Equal(("Đã xóa 2 máy khỏi Dữ liệu tổng", 0), (m.Status, m.Rows.Count));
            return true;
        });
        await vm.OpenMasterCommand.ExecuteAsync(null);
        Assert.Equal("PTH-KT-01", Assert.Single(db.Read()).Hostname);
        Assert.Equal(2, MasterStore.ReadRemoved(Path.Combine(dir, "danh-sach-bi-xoa.csv")).Count);   // restorable from Máy đã xóa…
    }

    [Fact]
    public async Task List_filters_apply_on_screen_and_the_master_exports_before_anything_loads()
    {
        var s = Login();
        MasterDb.For(s).Save(new[] { new SystemMachine("KeToan", "PTH-KT-01", "S1 | AA-AA-AA-AA-AA-01 | D1", "Dell OptiPlex 5080") });
        AppendScan(s, "PTH-KT-01", "KeToan", "S1", "AA:AA:AA:AA:AA:01", "D1");
        AppendScan(s, "PTH-VT-02", "VanThu", "S2", "BB:BB:BB:BB:BB:02", "D2");
        var dir = Path.Combine(_tmp, "soft9"); Directory.CreateDirectory(dir);
        var saved = Path.Combine(_tmp, "tong.csv");
        var vm = Mv(s, dir, pickSaveAs: _ => saved, showDialog: d =>
        {
            var m = (MasterDataViewModel)d;
            Assert.Equal(("Đang thấy 1 / 1 máy", 1, "Xuất 1 máy đang thấy (CSV)…"), (m.CountText, m.Rows[0].Stt, m.ExportLabel));
            m.AllChecked = true;
            Assert.Equal(("Xuất 1 máy đã tích (CSV)…", true), (m.ExportLabel, m.Rows[0].IsChecked));
            m.ExportCommand.Execute(null);
            return true;
        });

        Assert.Equal((1, "—", false), (vm.MasterCount, vm.ScannedText, vm.IsLoaded));   // nothing decrypted yet
        await vm.OpenMasterCommand.ExecuteAsync(null);
        Assert.Equal(new[] { "STT,Đơn vị,Tên máy,Hãng/Model,Thông tin máy", "1,KeToan,PTH-KT-01,Dell OptiPlex 5080,S1 | AA-AA-AA-AA-AA-01 | D1" },
            File.ReadAllLines(saved).Select(l => l.TrimStart('﻿')));

        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Equal(("2", "1", "Đang thấy 2 / 2 máy"), (vm.ScannedText, vm.NotOnSystemText, vm.MachineCountText));
        vm.MachineStatusFilter = "Chưa có trong hệ thống";
        Assert.Equal(("PTH-VT-02", 1), (Assert.Single(vm.VisibleMachines).Row.Hostname, vm.VisibleMachines[0].Stt));
        vm.MachineStatusFilter = MachinesViewModel.StatusFilters[0];
        vm.MachineSearch = "aa:aa";                                       // ids match with or without separators
        Assert.Equal("PTH-KT-01", Assert.Single(vm.VisibleMachines).Row.Hostname);
        vm.AllMachinesChecked = true;
        Assert.Equal("Xuất 1 máy đã tích (CSV)…", vm.ExportReportLabel);
        vm.AllMachinesChecked = false;
        vm.MachineSearch = ""; vm.MachineUnitFilter = "VanThu";
        Assert.Equal("Đang thấy 1 / 2 máy", vm.MachineCountText);

        vm.PendingStateFilter = "Trùng";
        Assert.Empty(vm.VisiblePending);
        vm.PendingStateFilter = "Máy mới";
        Assert.Equal("PTH-VT-02", Assert.Single(vm.VisiblePending).Hostname);
    }

    [Fact]
    public async Task Scans_from_before_the_scan_book_are_copied_in_once_then_only_the_book_is_read()
    {
        var s = Login();
        AppendScan(s, "PTH-KT-05", "KeToan", "S5", "AA:AA:AA:AA:AA:05", "D5");
        foreach (var f in Directory.GetFiles(_logs, "scanbook-*")) File.Delete(f);   // as logged by an older version
        var vm = Mv(s, Path.Combine(_tmp, "soft13"));

        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Equal("PTH-KT-05", Assert.Single(vm.PendingImport).Hostname);
        Assert.True(ScanBook.IsBuilt(_logs, s.Store.Meta.VaultId));
        Assert.Single(ScanBook.ReadAll(_logs, s.Store.Meta.VaultId, s.VaultKey));

        await vm.LoadCommand.ExecuteAsync(null);                              // from the book alone now
        Assert.Single(vm.PendingImport);
    }

    [Fact]
    public async Task An_ordinary_account_sees_and_exports_but_cannot_write_dữ_liệu_tổng()
    {
        var admin = Login();
        new VaultAdmin(admin).AddUser("nv01", "pw-5678", UserRole.User);
        AppendScan(admin, "PTH-KT-03", "KeToan", "S3", "CC:CC:CC:CC:CC:03", "D3");
        var user = VaultStore.Open(_root).Unlock("nv01", "pw-5678", DateTimeOffset.Now);
        var vm = Mv(user, Path.Combine(_tmp, "soft10"));
        await vm.LoadCommand.ExecuteAsync(null);

        Assert.Single(vm.PendingImport);
        Assert.Equal((false, MachinesViewModel.AdminOnly), (vm.IsAdmin, vm.AdminOnlyTip));
        Assert.False(vm.ApprovePendingCommand.CanExecute(null));
        Assert.False(vm.DiscardPendingCommand.CanExecute(null));
        Assert.True(vm.TransferToRepairCommand.CanExecute(null));
        Assert.True(vm.ExportPendingCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_mistaken_approval_is_undone_from_the_removed_machines_dialog()
    {
        var s = Login();
        var db = MasterDb.For(s);
        db.Save(new[] { new SystemMachine("KeToan", "PTH-KT-07", "S7 | AA-AA-AA-AA-AA-07 | D7", "Dell") });
        AppendScan(s, "PTH-KT-07", "VanThu", "S7", "AA:AA:AA:AA:AA:07", "D7");      // scanned under another unit
        var dir = Path.Combine(_tmp, "soft11"); Directory.CreateDirectory(dir);
        RemovedMachinesViewModel? seen = null;
        var vm = Mv(s, dir, showDialog: d =>
        {
            seen = (RemovedMachinesViewModel)d;
            var row = Assert.Single(seen.Rows);
            Assert.Equal(("KeToan", "VanThu · PTH-KT-07", 1), (row.Machine.Unit, row.NowText, row.Stt));
            Assert.False(seen.AllChecked);
            row.IsChecked = true;
            Assert.True(seen.AllChecked);
            Assert.Equal("Khôi phục 1 máy đã tích", seen.RestoreLabel);
            Task.Run(() => seen.RestoreCommand.ExecuteAsync(null)).GetAwaiter().GetResult();
            return true;
        });
        await vm.LoadCommand.ExecuteAsync(null);
        vm.AllPendingChecked = true;   // nothing is ticked at first
        await vm.ApprovePendingCommand.ExecuteAsync(null);                               // the move approved by mistake
        Assert.Equal("VanThu", Assert.Single(db.Read()).Unit);

        await vm.OpenRemovedCommand.ExecuteAsync(null);
        Assert.Equal("KeToan", Assert.Single(db.Read()).Unit);                // back as it was
        Assert.Equal("Đã khôi phục 1 máy vào Dữ liệu tổng", vm.Status);
        Assert.Equal(2, MasterStore.ReadRemoved(Path.Combine(dir, "danh-sach-bi-xoa.csv")).Count);   // the undone row is kept too
    }

    [Fact]
    public async Task Pending_machines_go_to_the_repair_log_as_one_intake_of_one_unit()
    {
        var s = Login();
        AppendScan(s, "PTH-KT-03", "KeToan", "S3", "CC:CC:CC:CC:CC:03", "D3");
        AppendScan(s, "PTH-KT-04", "KeToan", "S4", "DD:DD:DD:DD:DD:04", "D4");
        AppendScan(s, "PTH-VT-05", "VanThu", "S5", "EE:EE:EE:EE:EE:05", "D5");
        var dir = Path.Combine(_tmp, "soft12"); Directory.CreateDirectory(dir);
        var vm = Mv(s, dir, showDialog: d =>
        {
            var t = (TransferToRepairViewModel)d;
            Assert.Equal(new[] { "KeToan", "VanThu" }, t.Units);
            Assert.Equal(("VanThu", 1), (t.Unit, t.Rows.Count));              // the first ticked row's unit; one unit at a time
            t.Unit = "KeToan";
            Assert.Equal(new[] { 1, 2 }, t.Rows.Select(r => r.Stt));
            Assert.True(t.AllChecked);
            t.Rows[1].IsChecked = false;
            t.Repairer = "Nguyễn Văn An";
            t.SaveCommand.Execute(null);
            Assert.StartsWith("Nhập lý do sửa chữa cho máy", t.Error);
            t.Rows[0].Reason = "Không lên nguồn";
            Task.Run(() => t.SaveCommand.ExecuteAsync(null)).GetAwaiter().GetResult();
            return t.Saved > 0;
        });
        await vm.LoadCommand.ExecuteAsync(null);
        vm.AllPendingChecked = true;   // nothing is ticked at first
        vm.TransferToRepairCommand.Execute(null);

        var rec = Assert.Single(RepairStore.Read(Path.Combine(dir, RepairStore.FileName)));
        Assert.Equal(("KeToan", "admin", "Không lên nguồn", "Nguyễn Văn An", new DateTime(2026, 11, 26)), (rec.Unit, rec.Receiver, rec.Reason, rec.Repairer, rec.Received));
        Assert.Equal("Đã tiếp nhận 1 máy của KeToan vào Sửa chữa, cài đặt", vm.Status);
        Assert.Equal(3, vm.PendingImport.Count);                              // they still wait for approval
    }

    [Fact]
    public async Task Machines_typed_in_the_repair_log_wait_in_the_queue_survive_a_reload_and_export()
    {
        var s = Login();
        var masterDir = Path.Combine(_tmp, "soft6"); Directory.CreateDirectory(masterDir);
        MasterStore.AddPending(Path.Combine(masterDir, MasterStore.PendingFileName),
            new[] { new PendingEntry(DateTimeOffset.Now, "Sổ sửa chữa", new SystemMachine("KeToan", "PC-TAY", "SERTAY | |")) });
        string? saved = null;
        var vm = Mv(s, masterDir, pickSaveAs: _ => saved = Path.Combine(_tmp, "cho.csv"));
        await vm.LoadCommand.ExecuteAsync(null);
        var row = Assert.Single(vm.PendingImport);
        Assert.Equal(("Sổ sửa chữa", "KeToan", false), (row.Source, row.Unit, row.FromScan));

        vm.ExportPendingCommand.Execute(null);
        var lines = File.ReadAllLines(saved!);
        Assert.Equal("STT,Nguồn,Trạng thái,Đơn vị,Kiểm tra,Tên máy,Hãng/Model,Thông tin máy,Thời gian", lines[0].TrimStart('\uFEFF'));
        Assert.StartsWith("1,Sổ sửa chữa,Máy mới,KeToan,✓ KeToan,PC-TAY,,SERTAY | |,", lines[1]);

        vm.AllPendingChecked = true;   // nothing is ticked at first
        await vm.ApprovePendingCommand.ExecuteAsync(null);
        Assert.Equal("KeToan", Assert.Single(MasterDb.For(s).Read()).Unit);
        Assert.Empty(MasterStore.ReadPending(Path.Combine(masterDir, MasterStore.PendingFileName)));
    }

    [Fact]
    public async Task Dropped_scan_stays_hidden_until_the_machine_is_scanned_again()
    {
        var s = Login();
        AppendScan(s, "PTH-KT-09", "KeToan", "ZZ1", "AA:BB:CC:DD:EE:01", "DD1");
        var masterDir = Path.Combine(_tmp, "soft5"); Directory.CreateDirectory(masterDir);
        var vm = Mv(s, masterDir);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Single(vm.PendingImport);
        vm.AllPendingChecked = true;   // nothing is ticked at first
        await vm.DiscardPendingCommand.ExecuteAsync(null);
        Assert.Empty(vm.PendingImport);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Empty(vm.PendingImport);                              // still dropped after a reload
        await Task.Delay(20);
        AppendScan(s, "PTH-KT-09", "KeToan", "ZZ1", "AA:BB:CC:DD:EE:01", "DD1");
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Single(vm.PendingImport);                             // scanned again: back in the queue
    }

    [Fact]
    public async Task Import_seeds_the_master_so_a_matching_scan_is_on_system()
    {
        var s = Login();
        AppendScan(s, "PTH-KT-01", "HanhChinh", "ADF4122", "FC:9D:05:25:A9:CB", "ASDFKJ232KJ4");
        var masterDir = Path.Combine(_tmp, "soft2"); Directory.CreateDirectory(masterDir);
        // Seed the master before any scan is absorbed, with this machine under a different unit.
        Installer.Core.Scanning.MasterStore.SaveMaster(Path.Combine(masterDir, "du-lieu-tong.csv"),
            new[] { new Installer.Core.Scanning.SystemMachine("KeToan", null, "ADF4122 | FC-9D-05-25-A9-CB | ASDFKJ232KJ4") });
        var csv = Path.Combine(_tmp, "import.csv");
        File.WriteAllText(csv, "Đơn vị,Thông tin máy tính\r\nVanThu,ZZ9981K2 | 9C-7B-EF-10-22-80\r\n");
        var vm = Mv(s, masterDir, pickFile: () => csv);
        await vm.LoadCommand.ExecuteAsync(null);

        var row = Assert.Single(vm.MachineRows);
        Assert.Equal(Installer.Core.Scanning.SystemStatus.OnSystem, row.Status);
        Assert.Equal("Chờ duyệt chuyển đơn vị: KeToan → HanhChinh; bổ sung: + Hãng, + tên máy", row.Note);   // unit differs -> the move waits for approval
        Assert.Equal("KeToan", Assert.Single(MasterDb.For(s).Read()).Unit);
        Assert.False(File.Exists(Path.Combine(masterDir, "du-lieu-tong.csv")));          // the old plain file moved into the vault
        Assert.True(File.Exists(Path.Combine(masterDir, "du-lieu-tong.csv.da-chuyen")));
        var move = Assert.Single(vm.PendingImport);
        Assert.Equal(("Quét", "Chuyển đơn vị: KeToan → HanhChinh; bổ sung: + Hãng, + tên máy", "HanhChinh"), (move.Source, move.State, move.Unit));
        vm.AllPendingChecked = true;   // nothing is ticked at first
        await vm.ApprovePendingCommand.ExecuteAsync(null);
        Assert.Equal("Đã đưa 0 máy vào Dữ liệu tổng, chuyển đơn vị 1 máy", vm.Status);
        Assert.Equal("HanhChinh", Assert.Single(MasterDb.For(s).Read()).Unit);
        Assert.Contains("KeToan", File.ReadAllText(Path.Combine(masterDir, "danh-sach-bi-xoa.csv")));   // old row kept
        Assert.Empty(vm.PendingImport);

        await vm.ImportMachineListCommand.ExecuteAsync(null);                      // imports a second, unseen machine: it waits in Chờ duyệt
        Assert.DoesNotContain(MasterDb.For(s).Read(), m => m.Ids.Contains("ZZ9981K2"));
        Assert.Equal("Nhập file", Assert.Single(vm.PendingImport, r => r.Ids.Contains("ZZ9981K2")).Source);
    }

    [Fact]
    public void Users_tab_shows_live_sessions_and_unlock_frees_the_account()
    {
        var s = Login();
        new VaultAdmin(s).AddUser("nv01", "pw-n", UserRole.User);
        var locks = new SessionLocks(s.Store.Root);
        locks.TryAcquire("nv01", "PTH-HC-02", "SER-B", DateTimeOffset.UtcNow);
        locks.TryAcquire(s.Username, "PTH-KT-01", "SER-A", DateTimeOffset.UtcNow);

        var vm = Make(s);
        var me = vm.Users.Single(u => u.Username == s.Username);
        var nv = vm.Users.Single(u => u.Username == "nv01");
        Assert.Equal(("PTH-KT-01 (máy này)", false), (me.Machine, me.CanUnlock));   // own session: no unlock button
        Assert.Equal(("PTH-HC-02", true), (nv.Machine, nv.CanUnlock));

        vm.UnlockSessionCommand.Execute(nv);
        Assert.Equal(("—", false), (vm.Users.Single(u => u.Username == "nv01").Machine, vm.Users.Single(u => u.Username == "nv01").CanUnlock));
        Assert.Null(locks.TryAcquire("nv01", "PTH-VT-03", "SER-C", DateTimeOffset.UtcNow));   // free for another machine now
    }

    [Fact]
    public async Task Guest_switch_writes_vault_meta()
    {
        var s = Login();
        var vm = Make(s);
        Assert.False(vm.GuestEnabled);

        vm.GuestEnabled = true;
        for (var i = 0; i < 100 && !s.Store.GuestEnabled; i++) await Task.Delay(50);
        Assert.True(VaultStore.Open(s.Store.Root).GuestEnabled);

        vm.GuestEnabled = false;
        for (var i = 0; i < 100 && s.Store.GuestEnabled; i++) await Task.Delay(50);
        Assert.False(VaultStore.Open(s.Store.Root).GuestEnabled);
        Assert.False(Make(Login()).GuestEnabled);   // a fresh admin screen reads the switch from vault.meta
    }

    [Fact]
    public void Unit_tab_adds_normalised_imports_exports_and_deletes_only_after_confirming()
    {
        var csv = Path.Combine(_tmp, "don-vi.csv");
        File.WriteAllText(csv, "STT,Đơn vị\r\n1,ketoan\r\n2,Văn thư\r\n3,\r\n", new UTF8Encoding(true));
        string? saved = null;
        var answer = false;
        var vm = new AdminViewModel(Backend(Login()), () => null, () => null, _ => answer, () => { },
            pickFile: () => csv, pickSaveAs: _ => saved = Path.Combine(_tmp, "dv-out.csv"));
        vm.NewUnit = "lâm thao";
        Assert.Equal("Sẽ lưu là: LamThao", vm.NewUnitPreview);
        vm.AddUnitCommand.Execute(null);
        vm.NewUnit = "LAMTHAO";
        vm.AddUnitCommand.Execute(null);
        Assert.Equal("Đơn vị LamThao đã có trong danh sách", vm.Error);

        vm.ImportUnitsCommand.Execute(null);
        Assert.Equal(new[] { "Ketoan", "LamThao", "VanThu" }, vm.AllUnits);
        Assert.Equal("Đã nhập 2 đơn vị (2 đơn vị mới)", vm.Status);
        Assert.Equal(new[] { "Ketoan", "LamThao", "VanThu" }, VaultStore.Open(_root).Unlock("admin", "pw-1234", T0).Catalog.Units);

        vm.UnitSearch = "thu";
        Assert.Equal("VanThu", Assert.Single(vm.UnitRows).Name);
        vm.DeleteUnitCommand.Execute(vm.UnitRows[0]);          // "No"
        Assert.Equal(3, vm.AllUnits.Count);
        answer = true;
        vm.DeleteUnitCommand.Execute(vm.UnitRows[0]);
        Assert.Equal(new[] { "Ketoan", "LamThao" }, vm.AllUnits);

        vm.ExportUnitsCommand.Execute(null);
        Assert.Equal(new[] { "STT,Đơn vị", "1,Ketoan", "2,LamThao" }, File.ReadAllLines(saved!));

        // Ticked units: export only them, delete them together after a confirm.
        vm.UnitSearch = "";
        vm.UnitRows[1].IsChecked = true;
        Assert.Equal(("Xuất 1 đơn vị đã tích (CSV)…", "Xóa 1 đơn vị đã tích"), (vm.ExportUnitsLabel, vm.DeleteUnitsLabel));
        vm.ExportUnitsCommand.Execute(null);
        Assert.Equal(new[] { "STT,Đơn vị", "1,LamThao" }, File.ReadAllLines(saved!));
        vm.UnitTicks.AllChecked = true;
        vm.DeleteTickedUnitsCommand.Execute(null);
        Assert.Equal(("Đã xóa 2 đơn vị", 0), (vm.Status, vm.AllUnits.Count));
    }

    [Fact]
    public async Task Machine_import_skips_blank_rows_keeps_the_fuller_duplicate_and_reports_every_count()
    {
        var s = Login();
        var masterDir = Path.Combine(_tmp, "soft4"); Directory.CreateDirectory(masterDir);
        var masterPath = Path.Combine(masterDir, "du-lieu-tong.csv");
        MasterStore.SaveMaster(masterPath, new[] { new SystemMachine("KeToan", null, "OLD1 | | ") });
        var csv = Path.Combine(_tmp, "import4.csv");
        File.WriteAllText(csv, string.Join("\r\n",
            "Đơn vị,Thông tin máy tính",
            "KeToan,AAA1",                                   // same machine as the next row, fewer identifiers
            "KeToan,AAA1 | 10-20-30-40-50-60 | D1",
            "KeToan,",                                       // no identifiers: skipped
            "KeToan,OLD1",                                   // already in Dữ liệu tổng
            "KeToan,BBB2") + "\r\n", new UTF8Encoding(true));
        DuplicateMachinesViewModel? shown = null;
        var vm = Mv(s, masterDir, pickFile: () => csv, showDialog: d => { shown = (DuplicateMachinesViewModel)d; return true; });
        await vm.LoadCommand.ExecuteAsync(null);
        await vm.ImportMachineListCommand.ExecuteAsync(null);

        Assert.Equal(new[] { "OLD1 | |" }, MasterDb.For(s).Read().Select(m => m.Ids));          // untouched
        Assert.Equal(new[] { "AAA1 | 10-20-30-40-50-60 | D1", "BBB2" }, vm.PendingImport.Select(r => r.Ids).OrderBy(x => x));
        Assert.All(vm.PendingImport, r => Assert.Equal("Nhập file", r.Source));
        Assert.Equal("Đọc 5 dòng: 2 máy mới vào Chờ duyệt (Duyệt máy); 1 máy đã có trong Dữ liệu tổng nên không nhập; "
            + "1 dòng trùng máy trong file (giữ dòng đầy đủ hơn); 1 dòng trống Thông tin máy tính (bỏ qua)", vm.Status);
        // The machine already in Dữ liệu tổng is listed in "Máy trùng", not imported.
        var d = Assert.Single(shown!.Rows);
        Assert.Equal(("OLD1", "KeToan · —", 1), (d.Machine.Ids, d.InMaster, d.Stt));
        var saved = Path.Combine(_tmp, "trung.csv");
        shown = new DuplicateMachinesViewModel(new[] { new DuplicateRow(d.Machine, d.InMaster) }, _ => saved);
        shown.AllChecked = true;
        Assert.Equal("Xuất 1 máy đã tích (CSV)…", shown.ExportLabel);
        shown.ExportCommand.Execute(null);
        Assert.Contains("OLD1", File.ReadAllText(saved));
    }

    [Fact]
    public async Task Machine_import_holds_unknown_units_for_review_and_approves_once_every_unit_is_listed()
    {
        var s = Login();
        new VaultAdmin(s).UpdateUnits(new List<string> { "KeToan", "ThanhBa" });
        var masterDir = Path.Combine(_tmp, "soft3"); Directory.CreateDirectory(masterDir);
        var masterPath = Path.Combine(masterDir, "du-lieu-tong.csv");
        var csv = Path.Combine(_tmp, "import3.csv");
        File.WriteAllText(csv, "Đơn vị,Thông tin máy tính\r\nketoan,AAA1 | 10-20-30-40-50-60 | D1\r\nPhòng mới,BBB2\r\nThanh Baa,CCC3\r\n",
            new UTF8Encoding(true));
        var vm = Mv(s, masterDir, pickFile: () => csv);
        await vm.LoadCommand.ExecuteAsync(null);
        await vm.ImportMachineListCommand.ExecuteAsync(null);

        Assert.Empty(MasterDb.For(s).Read());                         // an import never writes Dữ liệu tổng: everything waits for approval
        Assert.Equal("Đọc 3 dòng: 3 máy mới vào Chờ duyệt (Duyệt máy)", vm.Status);
        PendingMachineRow P(string id) => vm.PendingImport.Single(r => r.Ids.StartsWith(id));
        Assert.Equal(("✓ KeToan", "⚠ chưa có", "⚠ chưa có"), (P("AAA1").CheckText, P("BBB2").CheckText, P("CCC3").CheckText));
        Assert.False(vm.ApprovePendingCommand.CanExecute(null));

        Assert.False(vm.AllPendingChecked);                           // nothing is ticked at first
        vm.AllPendingChecked = true;
        vm.AllPendingChecked = false;
        Assert.Equal(("Tích chọn máy cần duyệt", false), (vm.PendingRemainingText, vm.PendingImport.Any(r => r.IsChecked)));
        P("AAA1").IsChecked = true;
        Assert.Null(vm.AllPendingChecked);                            // some ticked
        vm.AllPendingChecked = true;
        Assert.True(vm.PendingImport.All(r => r.IsChecked));
        P("CCC3").Unit = "thanh ba";                                  // fixed in place
        Assert.Equal(("✓ ThanhBa", true), (P("CCC3").CheckText, P("CCC3").IsOk));
        Assert.Equal("Còn 1 máy đã tích chưa có đơn vị hợp lệ: PhongMoi", vm.PendingRemainingText);
        vm.AddPendingUnitsCommand.Execute(null);                      // PhongMoi is a real new unit
        Assert.Equal(new[] { "KeToan", "PhongMoi", "ThanhBa" }, vm.AllUnits);
        Assert.True(vm.ApprovePendingCommand.CanExecute(null));
        vm.AllPendingChecked = true;   // nothing is ticked at first
        await vm.ApprovePendingCommand.ExecuteAsync(null);

        Assert.Equal(new[] { "KeToan", "PhongMoi", "ThanhBa" }, MasterDb.For(s).Read().Select(m => m.Unit).OrderBy(u => u));
        Assert.False(vm.HasPending);
        Assert.Equal("Đã đưa 3 máy vào Dữ liệu tổng", vm.Status);
    }

    [Fact]
    public async Task Selecting_a_user_fills_the_form_and_reset_needs_the_password_twice()
    {
        var s = Login();
        new VaultAdmin(s).AddUser("nv01", "pw-nv01", UserRole.User);
        var vm = Make(VaultStore.Open(_root).Unlock("admin", "pw-1234", T0));
        vm.SelectedUser = vm.Users.Single(u => u.Username == "nv01");
        Assert.Equal(("nv01", UserRole.User, true, "Đang sửa: nv01"), (vm.NewUsername, vm.NewRole, vm.IsEditingUser, vm.UserFormTitle));

        vm.NewPassword = "Moi-2026"; vm.NewPasswordConfirm = "Moi-2025";
        await vm.ResetPasswordCommand.ExecuteAsync(null);
        Assert.Equal("Mật khẩu nhập lại không khớp", vm.Error);
        vm.NewPasswordConfirm = "Moi-2026";
        await vm.ResetPasswordCommand.ExecuteAsync(null);
        Assert.Equal("Đã đặt lại mật khẩu cho nv01", vm.Status);
        Assert.False(VaultStore.Open(_root).Unlock("nv01", "Moi-2026", T0).IsAdmin);

        vm.NewUserFormCommand.Execute(null);
        Assert.Equal(("", false, "Thêm người dùng mới"), (vm.NewUsername, vm.IsEditingUser, vm.UserFormTitle));
    }

    static async Task<AdminViewModel> ServerVm(FakeServerAdmin b, Func<object, bool>? dialog = null)
    {
        var vm = new AdminViewModel(b, () => null, () => null, _ => true, () => { }, deferLoad: true) { ShowDialog = dialog };
        await vm.InitialLoad;
        return vm;
    }

    [Fact]
    public async Task Cancelling_the_editor_drops_the_staged_data_files()
    {
        var b = new FakeServerAdmin();
        object? current = null;
        var vm = new AdminViewModel(b, () => null, () => null, _ => true, () => { }, o => current = o, () => null, Array.Empty<string>, deferLoad: true);
        await vm.InitialLoad;
        vm.NewPackageCommand.Execute(null);
        Assert.Equal(1, b.Discards);   // opening Quản trị clears what an abandoned editor left
        Assert.IsType<PackageEditorViewModel>(current).CancelCommand.Execute(null);
        Assert.Equal(2, b.Discards);
        Assert.Same(vm, current);
    }

    [Fact]
    public async Task Users_tab_server_mode_saves_a_unit_account_and_requires_its_unit()
    {
        var b = new FakeServerAdmin();
        var vm = await ServerVm(b);
        Assert.True(vm.IsServer);
        Assert.Equal(new[] { AccountRole.Centre, AccountRole.Unit }, vm.AccountRoles.Select(r => r.Role));   // one admin: never offered
        var admin = Assert.Single(vm.Users);
        Assert.Equal(("Quản trị", "—"), (admin.RoleText, admin.UnitText));

        vm.NewUserFormCommand.Execute(null);
        vm.NewUsername = "lt"; vm.NewAccountRole = AccountRole.Unit;
        Assert.True(vm.IsUnitRole);
        vm.NewPassword = "pw-1"; vm.NewPasswordConfirm = "pw-1";
        await vm.SaveUserCommand.ExecuteAsync(null);
        Assert.Equal(AdminViewModel.UnitRequired, vm.Error);
        vm.UserUnit = "KhongCo";
        await vm.SaveUserCommand.ExecuteAsync(null);
        Assert.Equal(AdminViewModel.UnitRequired, vm.Error);
        Assert.Empty(b.Calls);

        vm.UserUnit = "LamThau";                          // a typo: the box suggests the listed name
        Assert.Equal(new[] { "LamThao" }, vm.UserUnitSuggestions);
        vm.PickUserUnitCommand.Execute("LamThao");
        Assert.False(vm.HasUserUnitSuggestions);
        vm.UserUnit = "lamthao";                          // snaps to the list's spelling
        await vm.SaveUserCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);
        Assert.Equal("Đã thêm tài khoản lt", vm.Status);
        var lt = vm.Users.Single(u => u.Username == "lt");
        Assert.Equal(("Cán bộ đơn vị", "LamThao", true, false), (lt.RoleText, lt.UnitText, lt.MustChange, lt.UnitMissing));

        // a new account needs a password
        vm.NewUserFormCommand.Execute(null);
        vm.NewUsername = "tt"; vm.NewAccountRole = AccountRole.Centre;
        await vm.SaveUserCommand.ExecuteAsync(null);
        Assert.Equal("Mật khẩu mới không được để trống", vm.Error);

        // editing: a blank password keeps it, but the server resets the password with a unit change, so one is asked for
        vm.SelectedUser = vm.Users.Single(u => u.Username == "lt");
        Assert.Equal((AccountRole.Unit, "LamThao", true, "Sửa tài khoản lt", false), (vm.NewAccountRole, vm.UserUnit, vm.IsEditingUser, vm.UserFormTitle, vm.IsRoleLocked));
        vm.UserUnit = "HoaBinh";
        await vm.SaveUserCommand.ExecuteAsync(null);
        Assert.Equal(AdminViewModel.PasswordForRoleChange, vm.Error);
        vm.NewPassword = "pw-2"; vm.NewPasswordConfirm = "pw-2";
        await vm.SaveUserCommand.ExecuteAsync(null);
        Assert.Equal("Đã lưu tài khoản lt", vm.Status);
        Assert.Equal("HoaBinh", b.Accounts.Single(a => a.Username == "lt").Unit);

        // the admin row: role shown locked, neither saved nor deleted from here
        vm.SelectedUser = vm.Users.Single(u => u.Username == "sadmin");
        Assert.True(vm.IsRoleLocked);
        Assert.False(vm.SaveUserCommand.CanExecute(null));
        Assert.False(vm.RemoveUserCommand.CanExecute(null));
    }

    [Fact]
    public async Task Bulk_dialog_requires_the_password_twice_and_reports_the_count()
    {
        var b = new FakeServerAdmin();
        b.Catalog = b.Catalog with { Units = new() { "LamThao", "HoaBinh", "PhuNinh" } };
        b.Accounts.Add(new("LamThao", AccountRole.Unit, "LamThao", false, null));
        CreateUnitAccountsViewModel? seen = null;
        var vm = await ServerVm(b, d =>
        {
            var dlg = seen = Assert.IsType<CreateUnitAccountsViewModel>(d);
            var closed = (bool?)null;
            dlg.Close = ok => closed = ok;
            dlg.Password = "Bd-2026"; dlg.PasswordAgain = "";
            dlg.ConfirmCommand.Execute(null);
            Assert.Equal("Nhập lại mật khẩu", dlg.Error);
            dlg.PasswordAgain = "Bd-2025";
            dlg.ConfirmCommand.Execute(null);
            Assert.Equal("Mật khẩu nhập lại không khớp", dlg.Error);
            Assert.Null(closed);
            dlg.PasswordAgain = "Bd-2026";
            dlg.ConfirmCommand.Execute(null);
            return closed == true;
        });
        await vm.CreateUnitAccountsCommand.ExecuteAsync(null);
        Assert.Equal("Sẽ tạo 2 tài khoản · 1 đơn vị đã có tài khoản được giữ nguyên.", seen!.Summary);
        Assert.Equal("Đã tạo 2 tài khoản đơn vị (mật khẩu ban đầu chung, phải đổi ở lần đăng nhập đầu).", vm.Status);
        Assert.Equal("CreateUnitAccounts Bd-2026", Assert.Single(b.Calls));
        Assert.True(vm.Users.Single(u => u.Username == "phuninh").MustChange);
    }

    [Fact]
    public async Task A_new_unit_names_its_account_or_says_the_initial_password_is_missing()
    {
        var b = new FakeServerAdmin();
        var vm = await ServerVm(b);
        vm.NewUnit = "Phù Ninh";
        await vm.AddUnitCommand.ExecuteAsync(null);
        Assert.Equal("Đã thêm đơn vị PhuNinh" + AdminViewModel.NoUnitPassword, vm.Status);
        b.UnitPassword = true;
        vm.NewUnit = "Đoan Hùng";
        await vm.AddUnitCommand.ExecuteAsync(null);
        Assert.Equal("Đã thêm đơn vị DoanHung · tài khoản doanhung", vm.Status);
        Assert.Contains(vm.Users, u => u.Username == "doanhung");
    }

    [Fact]
    public async Task A_failed_server_load_leaves_the_screen_read_only()
    {
        var b = new FakeServerAdmin { FailUsers = true };
        var vm = await ServerVm(b);
        Assert.StartsWith("Không tải được dữ liệu quản trị từ máy chủ", vm.Error);
        Assert.False(vm.IsLoaded);
        Assert.False(vm.AddUnitCommand.CanExecute(null));
        Assert.False(vm.SaveSettingsCommand.CanExecute(null));
        Assert.False(vm.SaveUserCommand.CanExecute(null));
        vm.NewUnit = "PhuNinh";
        await vm.AddUnitCommand.ExecuteAsync(null);
        Assert.Equal(new[] { "LamThao", "HoaBinh" }, b.Catalog.Units);   // the server's list is untouched
    }

    [Fact]
    public async Task Server_mode_folder_user_commands_are_off_and_an_existing_name_is_not_overwritten()
    {
        var b = new FakeServerAdmin();
        b.Accounts.Add(new("lt", AccountRole.Unit, "LamThao", false, null));
        var vm = await ServerVm(b);
        vm.SelectedUser = vm.Users.Single(u => u.Username == "lt");
        Assert.False(vm.ResetPasswordCommand.CanExecute(null));   // would turn a Cán bộ đơn vị into Cán bộ trung tâm
        Assert.False(vm.AddUserCommand.CanExecute(null));

        vm.NewUserFormCommand.Execute(null);
        vm.NewUsername = "LT"; vm.NewAccountRole = AccountRole.Centre; vm.NewPassword = "pw-1"; vm.NewPasswordConfirm = "pw-1";
        await vm.SaveUserCommand.ExecuteAsync(null);
        Assert.Equal("Tên đăng nhập đã tồn tại", vm.Error);
        Assert.Empty(b.Calls);

        // an edit saves under the row's own name, whatever the name box holds
        vm.SelectedUser = vm.Users.Single(u => u.Username == "lt");
        vm.NewUsername = "khac"; vm.NewPassword = "pw-2"; vm.NewPasswordConfirm = "pw-2";
        await vm.SaveUserCommand.ExecuteAsync(null);
        Assert.Equal("SaveUser lt Unit LamThao", Assert.Single(b.Calls));
    }

    [Fact]
    public async Task New_bundle_waits_for_the_load_and_stays_off_after_a_failed_load()
    {
        using var gate = new ManualResetEventSlim(false);
        var b = new FakeServerAdmin { CatalogGate = gate };
        var me = Environment.CurrentManagedThreadId;
        var vm = new AdminViewModel(b, () => null, () => null, _ => true, () => { }, deferLoad: true);
        Assert.False(vm.NewBundleCommand.CanExecute(null));
        Assert.False(vm.FillIconsCommand.CanExecute(null));
        vm.NewBundleCommand.Execute(null);
        vm.GuestEnabled = true;                                   // nothing loaded yet: the switch goes back, nothing written
        Assert.DoesNotContain(me, b.CatalogReaders);              // no catalog read on this (the UI) thread
        Assert.False(vm.GuestEnabled);
        Assert.False(b.GuestEnabled);
        gate.Set();
        await vm.InitialLoad;
        Assert.True(vm.NewBundleCommand.CanExecute(null));
        Assert.True(vm.FillIconsCommand.CanExecute(null));       // re-evaluated once the load is done
        Assert.True(vm.OpenAddToBundleCommand.CanExecute(null));

        var failed = await ServerVm(new FakeServerAdmin { FailUsers = true });
        Assert.False(failed.NewBundleCommand.CanExecute(null));
        Assert.False(failed.OpenAddToBundleCommand.CanExecute(null));
    }

    static PackageEntry Pkg(string id, bool hidden = false, bool unit = false, bool guest = false) =>
        new(id, "Phần mềm " + id, "1.0", InstallerType.Exe, "setup.exe", "/S", null, 600, new DetectRule(null, null), new(), new(), new(),
            id + ".pkg.enc", "00", "AA==", Hidden: hidden, ForUnit: unit, ForGuest: guest);

    [Fact]
    public async Task Unit_and_guest_ticks_publish_and_new_versions_inherit_them()
    {
        var b = new FakeServerAdmin();
        b.Catalog = b.Catalog with { Packages = new() { Pkg("a"), Pkg("b", unit: true) } };
        var vm = await ServerVm(b);
        var a = vm.Packages.Single(r => r.Id == "a");
        Assert.Equal((false, false), (a.ForUnit, a.ForGuest));
        Assert.True(vm.Packages.Single(r => r.Id == "b").ForUnit);

        await vm.ToggleForUnitCommand.ExecuteAsync(a);
        Assert.Equal("SetVisibility a/1.0 True -", Assert.Single(b.Calls));
        Assert.True(b.Catalog.Packages.Single(p => p.Id == "a").ForUnit);
        Assert.True(vm.Packages.Single(r => r.Id == "a").ForUnit);              // the row is rebuilt from the published catalog
        await vm.ToggleForGuestCommand.ExecuteAsync(vm.Packages.Single(r => r.Id == "b"));
        Assert.Equal("SetVisibility b/1.0 - True", b.Calls[^1]);
        Assert.True(vm.Packages.Single(r => r.Id == "b").ForGuest);

        // A new version (folder vault, the same VaultAdmin the server backend runs) keeps both flags, as it keeps Hidden.
        var s = Login();
        var folder = Backend(s);
        folder.AddPackage(MakePackage(_tmp));
        Assert.Equal(1, folder.SetVisibility(new[] { ("demo", "1.0") }, true, true));
        Assert.Equal(0, folder.SetVisibility(new[] { ("demo", "1.0") }, true, null));   // nothing changed: nothing published
        folder.UpdatePackage("demo", MakePackage(_tmp, version: "2.0"), keepOld: false);
        var v2 = Assert.Single(s.Catalog.Packages);
        Assert.Equal(("2.0", true, true), (v2.Version, v2.ForUnit, v2.ForGuest));
    }

    [Fact]
    public async Task Bulk_bar_sets_and_clears_both_flags()
    {
        var b = new FakeServerAdmin();
        b.Catalog = b.Catalog with { Packages = new() { Pkg("a"), Pkg("b"), Pkg("c", guest: true) } };
        var vm = await ServerVm(b);
        Assert.False(vm.ShowTickedToUnitCommand.CanExecute(null));             // nothing ticked
        vm.Packages.Single(r => r.Id == "a").IsChecked = true;
        vm.Packages.Single(r => r.Id == "b").IsChecked = true;
        Assert.True(vm.ShowTickedToUnitCommand.CanExecute(null));

        await vm.ShowTickedToUnitCommand.ExecuteAsync(null);
        Assert.Equal(("SetVisibility a/1.0,b/1.0 True -", "Đã cho cán bộ đơn vị thấy 2 gói"), (b.Calls[^1], vm.Status));
        Assert.All(new[] { "a", "b" }, id => Assert.True(b.Catalog.Packages.Single(p => p.Id == id).ForUnit));
        Assert.False(vm.HasTickedPackages);                                    // the list is rebuilt

        vm.PackageTicks.AllChecked = true;
        await vm.ShowTickedToGuestCommand.ExecuteAsync(null);
        Assert.Equal(("SetVisibility a/1.0,b/1.0,c/1.0 - True", "Đã cho khách thấy 2 gói"), (b.Calls[^1], vm.Status));

        vm.PackageTicks.AllChecked = true;
        await vm.ClearUnitAndGuestCommand.ExecuteAsync(null);
        Assert.Equal(("SetVisibility a/1.0,b/1.0,c/1.0 False False", "Đã bỏ đơn vị và khách khỏi 3 gói"), (b.Calls[^1], vm.Status));
        Assert.All(b.Catalog.Packages, p => Assert.False(p.ForUnit || p.ForGuest));
    }

    [Fact]
    public void Columns_hidden_in_folder_mode()
    {
        var s = Login();
        Backend(s).AddPackage(MakePackage(_tmp));
        var vm = Make(s);
        Assert.False(vm.IsServer);                                             // the view collapses the columns and the bar on IsServer
        vm.PackageTicks.AllChecked = true;
        Assert.True(vm.HideTickedCommand.CanExecute(null));                    // Ẩn/Hiện stay as today
        Assert.False(vm.ShowTickedToUnitCommand.CanExecute(null));
        Assert.False(vm.ShowTickedToGuestCommand.CanExecute(null));
        Assert.False(vm.ClearUnitAndGuestCommand.CanExecute(null));
    }

    // ---- Máy chủ ----

    static async Task<AdminViewModel> MayChu(FakeServerAdmin b, Func<string?>? pick = null, Func<string, bool>? confirm = null)
    {
        var vm = new AdminViewModel(b, () => null, () => null, confirm ?? (_ => true), () => { }, pickFile: pick, deferLoad: true);
        await vm.InitialLoad;
        return vm;
    }

    [Fact]
    public async Task Publishing_a_release_fills_the_version_and_updates_the_band()
    {
        var b = new FakeServerAdmin();
        string? file = @"D:\Dự án 1\SecureInstaller-3.4.0.zip";
        var vm = await MayChu(b, () => file);
        Assert.Equal(("Chưa có bản nào trên máy chủ", ""), (vm.ReleaseText, vm.ReleaseAtText));
        Assert.False(vm.PublishReleaseCommand.CanExecute(null));                // no zip picked yet
        await vm.PickReleaseCommand.ExecuteAsync(null);
        Assert.Equal((file, "3.4.0"), (vm.ReleaseZip, vm.ReleaseVersion));

        b.PublishError = "lý do";
        await vm.PublishReleaseCommand.ExecuteAsync(null);
        Assert.Equal(("lý do", "Chưa có bản nào trên máy chủ"), (vm.Error, vm.ReleaseText));
        b.PublishError = null;
        vm.ReleaseVersion = " 3.4.0 ";
        await vm.PublishReleaseCommand.ExecuteAsync(null);
        Assert.Equal($"Publish {file} 3.4.0", Assert.Single(b.Calls));
        Assert.Equal(("Đang có trên máy chủ: 3.4.0", "đưa lên 03/12/2026 08:05"), (vm.ReleaseText, vm.ReleaseAtText));
        Assert.Equal("Đã đưa bản 3.4.0 lên máy chủ", vm.Status);
        Assert.False(vm.PublishReleaseCommand.CanExecute(null));                // the same zip is not sent twice

        file = @"D:\khac.txt";                                                  // a bad file is told at once and not kept
        await vm.PickReleaseCommand.ExecuteAsync(null);
        Assert.Equal((Strings.ReleaseBadZip, null, ""), (vm.Error, vm.ReleaseZip, vm.ReleaseVersion));
    }

    [Fact]
    public async Task Saving_addresses_cleans_the_lines_and_refuses_a_bad_list_before_sending()
    {
        var b = new FakeServerAdmin();
        var vm = await MayChu(b, confirm: m => throw new InvalidOperationException(m));   // the list holds the connected address: no question
        Assert.Equal(("maychu.trungtam" + Environment.NewLine + "4.44.10.5", "8443"), (vm.AddressesText, vm.PortText));
        foreach (var (text, port, error) in new[]
                 {
                     (" \r\n ", "8443", AdminViewModel.AddressesEmpty),
                     ("4.44.10.5\r\nhttp://x", "8443", string.Format(AdminViewModel.AddressBad, "http://x")),
                     ("4.44.10.5\r\n4.44.10.5", "8443", AdminViewModel.AddressTwice),
                     ("4.44.10.5", "0", AdminViewModel.PortBad), ("4.44.10.5", "65536", AdminViewModel.PortBad), ("4.44.10.5", "x", AdminViewModel.PortBad),
                 })
        {
            (vm.AddressesText, vm.PortText) = (text, port);
            await vm.SaveAddressesCommand.ExecuteAsync(null);
            Assert.Equal(error, vm.Error);
        }
        Assert.Empty(b.Calls);

        (vm.AddressesText, vm.PortText) = ("  4.44.10.5 \r\n\r\nmaychu.moi\n", " 8443 ");
        await vm.SaveAddressesCommand.ExecuteAsync(null);
        Assert.Equal("SaveConfig 4.44.10.5,maychu.moi 8443", Assert.Single(b.Calls));
        Assert.Equal("Đã lưu danh sách địa chỉ máy chủ", vm.Status);
        Assert.Equal("4.44.10.5" + Environment.NewLine + "maychu.moi", vm.AddressesText);
    }

    [Theory]
    [InlineData("maychu.moi", "8443")]
    [InlineData("4.44.10.5", "9443")]                                           // the right address on another port cuts them off as well
    public async Task List_without_the_connected_address_asks(string address, string port)
    {
        var b = new FakeServerAdmin();
        var answer = false;
        var asked = new List<string>();
        var vm = await MayChu(b, confirm: m => { asked.Add(m); return answer; });
        (vm.AddressesText, vm.PortText) = (address, port);
        await vm.SaveAddressesCommand.ExecuteAsync(null);
        Assert.Equal(string.Format(AdminViewModel.AddressMissing, "4.44.10.5", 8443), Assert.Single(asked));
        Assert.Empty(b.Calls);
        answer = true;
        await vm.SaveAddressesCommand.ExecuteAsync(null);
        Assert.Equal($"SaveConfig {address} {port}", Assert.Single(b.Calls));
    }

    [Fact]
    public async Task A_failed_server_tab_load_leaves_it_read_only_and_the_other_tabs_working()
    {
        var b = new FakeServerAdmin { FailServerTab = true };
        var vm = await MayChu(b, () => "a.zip");
        Assert.StartsWith("Không tải được dữ liệu quản trị từ máy chủ", vm.ServerTabError);
        Assert.Null(vm.Error);
        Assert.False(vm.IsServerTabLoaded);
        Assert.False(vm.PickReleaseCommand.CanExecute(null));
        Assert.False(vm.PublishReleaseCommand.CanExecute(null));
        Assert.False(vm.SaveAddressesCommand.CanExecute(null));
        Assert.True(vm.IsLoaded);
        Assert.True(vm.AddUnitCommand.CanExecute(null));

        using var gate = new ManualResetEventSlim(false);
        var loading = new AdminViewModel(new FakeServerAdmin { CatalogGate = gate }, () => null, () => null, _ => true, () => { }, deferLoad: true);
        Assert.False(loading.SaveAddressesCommand.CanExecute(null));            // before the load
        gate.Set();
        await loading.InitialLoad;
        Assert.True(loading.SaveAddressesCommand.CanExecute(null));
    }

    [Fact]
    public void Tab_hidden_in_folder_mode()
    {
        var s = Login();
        var vm = Make(s);
        Assert.False(vm.IsServer);                                              // the view collapses the tab on IsServer (SelfCheckTests builds it)
        Assert.False(vm.PickReleaseCommand.CanExecute(null));
        Assert.False(vm.PublishReleaseCommand.CanExecute(null));
        Assert.False(vm.SaveAddressesCommand.CanExecute(null));
        var f = Backend(s);
        Assert.Throws<NotSupportedException>(() => f.ServerAddress);
        Assert.Throws<NotSupportedException>(() => f.ReadAppRelease());
        Assert.Throws<NotSupportedException>(() => f.ReadReleaseVersion("a.zip"));
        Assert.Throws<NotSupportedException>(() => f.PublishAppRelease("a.zip", "1.0"));
        Assert.Throws<NotSupportedException>(() => f.ReadServerConfig());
        Assert.Throws<NotSupportedException>(() => f.SaveServerConfig(new(), 1));
    }
}
