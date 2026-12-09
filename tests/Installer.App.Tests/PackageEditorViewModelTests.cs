using System.IO;
using Installer.App.ViewModels;
using Installer.Core.Model;
using Installer.Core.Vault;

namespace Installer.App.Tests;

public class PackageEditorViewModelTests
{
    PackageDraft? _saved;
    bool _cancelled;
    string? _nextFile;
    IReadOnlyList<string> _nextFiles = Array.Empty<string>();
    Func<PackageDraft, Task>? _saveOverride;

    PackageEditorViewModel Make(PackageEntry? existing = null,
        Func<string, (string?, string?, string?)>? readInfo = null, Func<string, InstallerKind>? detect = null) =>
        new(existing, () => _nextFile, () => _nextFiles,
            d => _saveOverride?.Invoke(d) ?? Task.FromResult(_saved = d), () => _cancelled = true,
            readInfo ?? (_ => ("7-Zip 24.08 (x64 edition)", "24.08.00.0", "{23170F69-40C1-2702-2408-000001000000}")),
            detect ?? (_ => InstallerKind.Unknown));

    [Fact]
    public void Picked_data_files_go_into_DuLieu_under_the_package_id_overwriting_and_the_preview_shows_the_final_name()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "SI_dl Dự án " + Guid.NewGuid().ToString("N"));
        try
        {
            var picked = Path.Combine(tmp, "chon"); Directory.CreateDirectory(picked);
            File.WriteAllText(Path.Combine(picked, "LamThao.cfg"), "moi");
            File.WriteAllText(Path.Combine(picked, "ThanhBa.cfg"), "tb");
            var dataRoot = Path.Combine(tmp, "DuLieu");
            var old = Path.Combine(dataRoot, "qlvbdh", "LamThao.cfg");
            Directory.CreateDirectory(Path.GetDirectoryName(old)!); File.WriteAllText(old, "cu"); File.SetAttributes(old, FileAttributes.ReadOnly);

            var vm = new PackageEditorViewModel(null, () => null, () => _nextFiles, _ => Task.CompletedTask, () => { }, dataRoot: dataRoot);
            Assert.False(vm.PickDataFilesCommand.CanExecute(null));         // no id yet: no folder name
            vm.Id = "qlvbdh";
            Assert.True(vm.PickDataFilesCommand.CanExecute(null));
            _nextFiles = new[] { Path.Combine(picked, "LamThao.cfg"), Path.Combine(picked, "ThanhBa.cfg") };
            vm.PickDataFilesCommand.Execute(null);

            Assert.Equal("moi", File.ReadAllText(old));                       // overwritten, even read-only
            Assert.Equal(@"DuLieu\qlvbdh · 2 file", vm.DataFolderText);
            vm.DataTargetDir = @"C:\Program Files\QLVBDH\config";
            vm.DataFilesText = "config.ini";                                  // a bare line is the name after copying the unit's file
            Assert.Equal("Xem trước với đơn vị LamThao (ghi đè nếu đã có):\nLamThao.cfg → " + @"C:\Program Files\QLVBDH\config\config.ini",
                vm.DataPreview);
            vm.DataFilesText = "{DonVi} => config.ini";
            Assert.Equal("Xem trước với đơn vị LamThao (ghi đè nếu đã có):\nLamThao.cfg → " + @"C:\Program Files\QLVBDH\config\config.ini",
                vm.DataPreview);
        }
        finally { try { foreach (var f in Directory.GetFiles(tmp, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(tmp, true); } catch { } }
    }

    [Fact]
    public void Picking_an_msi_prefills_empty_fields_and_product_code()
    {
        var vm = Make();
        _nextFile = @"D:\Bản cài\7z2408-x64.msi";
        vm.PickInstallerCommand.Execute(null);

        Assert.Equal(_nextFile, vm.InstallerPath);
        Assert.Equal(InstallerType.Msi, vm.Type);
        Assert.Equal("7-Zip 24.08 (x64 edition)", vm.Name);
        Assert.Equal("24.08.00.0", vm.Version);
        Assert.Equal("7-zip-24.08-x64-edition", vm.Id);
        vm.SaveCommand.Execute(null);
        Assert.Equal("{23170F69-40C1-2702-2408-000001000000}", _saved!.Detect.ProductCode);
        Assert.Null(_saved.Detect.DisplayNameRegex);
    }

    [Fact]
    public void Picking_an_exe_sets_a_name_regex_without_the_version_token()
    {
        var vm = Make(readInfo: _ => ("7-Zip 24.08", "24.08", null));
        _nextFile = @"D:\setup.exe";
        vm.PickInstallerCommand.Execute(null);
        Assert.Equal("(?<![A-Za-z0-9])7-Zip(?![A-Za-z])", vm.DisplayNameRegex);
    }

    [Fact]
    public void Prefill_never_overwrites_what_the_admin_typed_and_exe_skips_product_code()
    {
        var vm = Make();
        vm.Name = "Trình nén"; vm.Version = "1.0"; vm.Id = "nen";
        _nextFile = @"D:\setup.EXE";
        vm.PickInstallerCommand.Execute(null);

        Assert.Equal(("Trình nén", "1.0", "nen"), (vm.Name, vm.Version, vm.Id));
        Assert.Equal(InstallerType.Exe, vm.Type);
        Assert.False(string.IsNullOrEmpty(vm.DisplayNameRegex));
        vm.SaveCommand.Execute(null);
        Assert.Null(_saved!.Detect.ProductCode);
    }

    [Fact]
    public void Unreadable_file_leaves_fields_for_manual_entry()
    {
        var vm = Make(readInfo: _ => (null, null, null));
        _nextFile = @"D:\tool.zip";
        vm.PickInstallerCommand.Execute(null);
        Assert.Equal(InstallerType.Zip, vm.Type);
        Assert.Equal(("", "", ""), (vm.Name, vm.Version, vm.Id));
    }

    [Theory]
    [InlineData("", "a", "1.0", true, "Nhập tên phần mềm")]
    [InlineData("A", "có dấu", "1.0", true, "Mã phần mềm chỉ được chứa chữ không dấu, số, dấu chấm, gạch ngang hoặc gạch dưới")]
    [InlineData("A", "a", " ", true, "Nhập phiên bản")]
    [InlineData("A", "a", "1.0", false, PackageEditorViewModel.NoInstaller)]
    public async Task Save_validates_and_shows_error(string name, string id, string version, bool installer, string error)
    {
        var vm = Make(readInfo: _ => (null, null, null));
        if (installer) { _nextFile = @"D:\a.exe"; vm.PickInstallerCommand.Execute(null); }
        vm.Name = name; vm.Id = id; vm.Version = version;
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(error, vm.Error);
        Assert.Null(_saved);
    }

    [Fact]
    public async Task Save_passes_the_draft_with_extras_and_options()
    {
        var vm = Make();
        _nextFile = @"D:\7z.msi";
        vm.PickInstallerCommand.Execute(null);
        _nextFiles = new[] { @"D:\a\config.ini", @"D:\a\license.key" };
        vm.AddExtraFilesCommand.Execute(null);
        vm.AddExtraFilesCommand.Execute(null); // picking the same files again does not duplicate them
        vm.SilentArgs = "ALLUSERS=1";
        vm.TimeoutText = "600";
        vm.BlockIfWindowsCracked = true;

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Null(vm.Error);
        var d = Assert.IsType<PackageDraft>(_saved);
        Assert.Equal(@"D:\7z.msi", d.InstallerPath);
        Assert.Equal(new[] { @"D:\a\config.ini", @"D:\a\license.key" }, d.ExtraFiles);
        Assert.Equal(("ALLUSERS=1", 600, InstallerType.Msi), (d.SilentArgs, d.TimeoutSec, d.Type));
        Assert.Equal("{23170F69-40C1-2702-2408-000001000000}", d.Detect.ProductCode);
        Assert.Equal("block_if_windows_cracked", Assert.Single(d.Rules).Type);
        Assert.Null(d.Uninstall);
    }

    [Fact]
    public async Task Save_failure_is_shown_and_busy_clears()
    {
        var vm = Make();
        _nextFile = @"D:\7z.msi";
        vm.PickInstallerCommand.Execute(null);
        var gate = new TaskCompletionSource();
        _saveOverride = async _ => { await gate.Task; throw new InvalidDataException("Phần mềm 7zip phiên bản 24.08 đã tồn tại"); };

        var run = vm.SaveCommand.ExecuteAsync(null);
        Assert.True(vm.IsBusy);
        Assert.False(vm.CancelCommand.CanExecute(null));
        gate.SetResult();
        await run;

        Assert.False(vm.IsBusy);
        Assert.Equal("Phần mềm 7zip phiên bản 24.08 đã tồn tại", vm.Error);
    }

    [Fact]
    public void Editing_prefills_from_the_entry_and_keeps_the_installer()
    {
        var e = new PackageEntry("7zip", "7-Zip", "24.08", InstallerType.Msi, "7z.msi", "ALLUSERS=1", @"C:\Tools", 900,
            new DetectRule("{X}", "^7-Zip"), new(), new(), new() { new RuleSpec("require_internet") }, "b", "s", "k",
            Uninstall: new UninstallSpec("command", "uninst.exe", "/S"));
        var vm = Make(e);

        Assert.True(vm.IsEdit);
        Assert.Equal(("7zip", "7-Zip", "24.08", "ALLUSERS=1", @"C:\Tools", "900"),
            (vm.Id, vm.Name, vm.Version, vm.SilentArgs, vm.TargetDir, vm.TimeoutText));
        Assert.Equal("^7-Zip", vm.DisplayNameRegex);
        Assert.True(vm.RequireInternet);
        Assert.Null(vm.InstallerPath);
        Assert.Equal("7z.msi", Assert.Single(vm.ExistingFiles).Name);
        Assert.False(vm.KeepOldEnabled);
        Assert.Equal("Chọn file cài mới để giữ bản cũ", vm.KeepOldHint);
    }

    [Fact]
    public async Task Edit_round_trip_keeps_product_code_and_uninstall_spec()
    {
        var spec = new UninstallSpec("command", "uninst.exe", "/S");
        var e = new PackageEntry("7zip", "7-Zip", "24.08", InstallerType.Msi, "7z.msi", "", null, 900,
            new DetectRule("{X}", "^7-Zip"), new(), new(), new(), "b", "s", "k", Uninstall: spec);
        var vm = Make(e);
        vm.InstallerPath = @"D:z.msi";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("{X}", _saved!.Detect.ProductCode);
        Assert.Equal(spec, _saved.Uninstall);
    }

    [Fact]
    public void Cancel_calls_back()
    {
        Make().CancelCommand.Execute(null);
        Assert.True(_cancelled);
    }

    [Fact]
    public void Version_prefill_keeps_only_the_numeric_part()
    {
        var vm = Make(readInfo: _ => ("Tool", "10.0.1 (build 5)", null));
        _nextFile = @"D:	ool.exe";
        vm.PickInstallerCommand.Execute(null);
        Assert.Equal("10.0.1", vm.Version);

        var vm2 = Make(readInfo: _ => ("Tool", "phiên bản mới", null));
        vm2.PickInstallerCommand.Execute(null);
        Assert.Equal("", vm2.Version);
    }

    [Fact]
    public async Task Invalid_typed_version_is_refused_without_calling_save()
    {
        var vm = Make();
        _nextFile = @"D:z.msi";
        vm.PickInstallerCommand.Execute(null);
        vm.Version = "1.0 beta";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Phiên bản chỉ được chứa chữ không dấu, số, dấu chấm, gạch ngang hoặc gạch dưới", vm.Error);
        Assert.Null(_saved);
    }

    [Theory]
    [InlineData("Công cụ Đồ họa", "cong-cu-do-hoa")]
    [InlineData("  7-Zip 24.08 (x64)  ", "7-zip-24.08-x64")]
    public void Slug_strips_vietnamese_marks_and_collapses_dashes(string name, string id) =>
        Assert.Equal(id, Installer.Core.Updates.UpdateImporter.Slug(name));

    [Fact]
    public async Task Edit_keeps_post_actions_and_icon_unless_dropped()
    {
        var post = new List<PostAction> { new("copy", "a.ini", @"C:.ini") };
        var e = new PackageEntry("7zip", "7-Zip", "24.08", InstallerType.Msi, "7z.msi", "", null, 900,
            new DetectRule(null, null), new() { "HuongDan.pdf" }, post, new(), "b", "s", "k", IconPngB64: "aWNvbg==");
        var vm = Make(e);
        Assert.Equal("Giữ icon hiện tại", vm.IconText);
        Assert.Contains(vm.ExistingFiles, r => r.Name == "HuongDan.pdf");
        _nextFile = @"D:z.msi";
        vm.PickInstallerCommand.Execute(null);

        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(post, _saved!.PostActions);
        Assert.Equal("aWNvbg==", _saved.KeepIconPngB64);

        vm.ClearIconCommand.Execute(null);
        Assert.Equal("Mặc định", vm.IconText);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Null(_saved.KeepIconPngB64);
    }

    [Fact]
    public async Task Inputs_are_disabled_while_saving()
    {
        var vm = Make();
        _nextFile = @"D:z.msi";
        vm.PickInstallerCommand.Execute(null);
        var gate = new TaskCompletionSource();
        _saveOverride = _ => gate.Task;
        var run = vm.SaveCommand.ExecuteAsync(null);
        Assert.False(vm.IsIdle);
        gate.SetResult();
        await run;
        Assert.True(vm.IsIdle);
    }

    [Fact]
    public void Picking_a_detected_installer_shows_the_kind_and_prefills_silent_args()
    {
        var vm = Make(detect: _ => InstallerKind.Nsis);
        _nextFile = @"D:\Bản cài\setup.exe";
        vm.PickInstallerCommand.Execute(null);

        Assert.Equal("Đã nhận diện: NSIS", vm.KindText);
        Assert.Null(vm.KindWarning);
        Assert.Equal("/S", vm.SilentArgs);

        // Still the previous kind's default, so a different installer replaces it; a hand edit is kept.
        var next = Make(detect: _ => InstallerKind.Inno);
        next.Kind = InstallerKind.Nsis; next.SilentArgs = "/S";
        next.PickInstallerCommand.Execute(null);
        Assert.Equal("/VERYSILENT /SUPPRESSMSGBOXES /NORESTART", next.SilentArgs);
        vm.SilentArgs = "/S /D=X";
        vm.PickInstallerCommand.Execute(null);
        Assert.Equal("/S /D=X", vm.SilentArgs);
    }

    [Fact]
    public void Unknown_kind_warns_but_still_saves()
    {
        var vm = Make();
        _nextFile = @"D:\setup.exe";
        vm.PickInstallerCommand.Execute(null);

        Assert.Equal("Không nhận diện được loại bộ cài — hãy nhập tham số cài ngầm", vm.KindWarning);
        Assert.Null(vm.KindText);
        Assert.Equal("", vm.SilentArgs);
        vm.SaveCommand.Execute(null);
        Assert.Equal(InstallerKind.Unknown, _saved!.Kind);
    }

    static PackageEntry Stored() => new("p", "P", "1.0", InstallerType.Exe, "setup.exe", "/S", null, 900, new DetectRule(null, null),
        new() { "d.pdf" }, new(), new(), "b", "s", "k", PreScript: "pre.cmd", Extras: new() { "a.ini", "sub/b.txt" });

    [Fact]
    public void Change_signer_dialog_refuses_unsigned_invalid_and_the_same_signer()
    {
        var sig = new Dictionary<string, Installer.Core.Platform.SignerInfo?>
        {
            ["a.exe"] = null, ["b.msi"] = new("CN=Moi", false), ["c.exe"] = new("CN=Cu", true), ["d.exe"] = new("CN=Moi", true),
        };
        string? next = null;
        var d = new ChangeSignerViewModel("CN=Cu", () => next, p => sig[p]);
        Assert.Equal("Hãng ký hiện tại: CN=Cu", d.CurrentText);
        d.Verified = true;
        foreach (var f in new[] { "a.exe", "b.msi" })
        {
            next = f;
            d.PickCommand.Execute(null);
            Assert.Equal(f, d.Path);
            Assert.Equal(ChangeSignerViewModel.NotSigned, d.Error);
            Assert.Null(d.NewSignerText);
            Assert.False(d.ConfirmCommand.CanExecute(null));
        }
        next = "c.exe";
        d.PickCommand.Execute(null);
        Assert.Null(d.Error);
        Assert.False(d.ConfirmCommand.CanExecute(null));   // the signer it already has

        next = "d.exe";
        d.PickCommand.Execute(null);
        Assert.Equal("Hãng ký mới: CN=Moi  ✓ chữ ký hợp lệ", d.NewSignerText);
        Assert.False(d.Verified);                           // a new file clears the tick given for the previous one
        Assert.False(d.ConfirmCommand.CanExecute(null));
        d.Verified = true;
        Assert.True(d.ConfirmCommand.CanExecute(null));
        d.Verified = false;
        Assert.False(d.ConfirmCommand.CanExecute(null));   // the admin must tick the check box

        next = null;
        d.PickCommand.Execute(null);                        // picker cancelled: the file stays
        Assert.Equal("d.exe", d.Path);
        bool? closed = null;
        d.Close = ok => closed = ok;
        d.Verified = true;
        d.ConfirmCommand.Execute(null);
        Assert.Equal((true, "CN=Moi"), (closed, d.NewSigner));

        Assert.Equal("Hãng ký hiện tại: " + Installer.Core.Strings.ImportUnverified, new ChangeSignerViewModel(null, () => null, _ => null).CurrentText);
    }

    [Fact]
    public async Task Change_signer_line_shows_the_new_signer_and_the_save_uses_it()
    {
        PackageEditorViewModel? vm = null;
        var busy = new List<bool>();
        vm = new PackageEditorViewModel(Stored() with { Signer = "CN=Cu" }, () => null, () => _nextFiles, d => Task.FromResult(_saved = d), () => { },
            _ => (null, null, null), _ => InstallerKind.Unknown, changeSigner: e =>
            {
                busy.Add(vm!.IsBusy);                                       // the dialog is open: not busy
                return e.Signer == "CN=Cu" ? () => { busy.Add(vm!.IsBusy); return Task.FromResult("CN=Moi"); } : null;
            });
        Assert.True(vm.CanChangeSigner);
        Assert.Equal("Hãng ký số: CN=Cu", vm.SignerText);
        await vm.ChangeSignerCommand.ExecuteAsync(null);
        Assert.Equal("Hãng ký số: CN=Moi", vm.SignerText);
        Assert.Equal(new[] { false, true }, busy);                         // busy only while saving
        Assert.False(vm.IsBusy);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("CN=Moi", _saved!.Edit!.Existing.Signer);

        var failing = new PackageEditorViewModel(Stored(), () => null, () => _nextFiles, d => Task.CompletedTask, () => { },
            _ => (null, null, null), _ => InstallerKind.Unknown, changeSigner: _ => () => throw new Installer.Core.Errors.UserMessageException("lỗi lưu"));
        Assert.Equal("Hãng ký số: " + Installer.Core.Strings.ImportUnverified, failing.SignerText);
        await failing.ChangeSignerCommand.ExecuteAsync(null);
        Assert.Equal("lỗi lưu", failing.Error);

        Assert.False(Make(Stored()).CanChangeSigner);   // no admin save path given
        Assert.False(new PackageEditorViewModel(null, () => null, () => _nextFiles, d => Task.CompletedTask, () => { },
            changeSigner: _ => null).CanChangeSigner);   // a new package has no signer to change
    }

    [Fact]
    public async Task Editor_saves_external_source_and_uninstall_below()
    {
        var vm = Make(Stored());
        Assert.Equal(new[] { "Tải tay", "Do hệ thống khác cập nhật", "Không cập nhật" }, vm.UpdateSourceOptions.Select(o => o.Label));
        Assert.Equal(new[] { "manual", "external", "pinned" }, vm.UpdateSourceOptions.Select(o => o.Value));
        Assert.Equal("manual", vm.UpdateSource);
        Assert.False(vm.IsFixedSource);
        Assert.False(vm.UninstallBelowOn);

        vm.UninstallBelowText = "5.0";   // the box counts only when the switch is on
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(("manual", ""), (_saved!.UpdateSource, _saved.UninstallBelow));

        vm.UpdateSource = "external";
        vm.UninstallBelowOn = true;
        vm.UninstallBelowText = " 5.0 ";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(("external", "5.0"), (_saved!.UpdateSource, _saved.UninstallBelow));

        var again = Make(Stored() with { UpdateSource = "external", UninstallBelow = "5.0" });
        Assert.Equal(("external", true, "5.0"), (again.UpdateSource, again.UninstallBelowOn, again.UninstallBelowText));
        Assert.Equal("external", PackageSource.ApplyMeta(Stored(), _saved).UpdateSource);
        Assert.Equal("5.0", PackageSource.ApplyMeta(Stored(), _saved).UninstallBelow);
        Assert.Null(PackageSource.ApplyMeta(Stored() with { UninstallBelow = "5.0" }, _saved with { UninstallBelow = "" }).UninstallBelow);
    }

    [Fact]
    public async Task Editor_shows_winget_source_read_only()
    {
        var vm = Make(Stored() with { UpdateSource = "winget:7zip.7zip" });
        Assert.True(vm.IsFixedSource);
        Assert.Equal("Danh mục winget: 7zip.7zip", vm.FixedSourceText);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("winget:7zip.7zip", _saved!.UpdateSource);   // kept as is

        var url = Make(Stored() with { UpdateSource = "url:https://hang.vn/tai/setup.zip#setup.exe" });
        Assert.Equal("Link hãng: https://hang.vn/tai/setup.zip#setup.exe", url.FixedSourceText);
        url.UpdateSource = null!;   // what the hidden combo pushes back
        await url.SaveCommand.ExecuteAsync(null);
        Assert.Equal("url:https://hang.vn/tai/setup.zip#setup.exe", _saved!.UpdateSource);
        Assert.Equal("Link hãng: https://hang.vn/tai/setup.zip#setup.exe", url.FixedSourceText);
    }

    [Fact]
    public async Task Uninstall_below_must_be_a_version_when_the_switch_is_on()
    {
        var vm = Make(Stored());
        vm.UninstallBelowText = "bản cũ";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);                    // off: the box is ignored
        vm.UninstallBelowOn = true;
        _saved = null;
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(PackageEditorViewModel.BadUninstallBelow, vm.Error);
        Assert.Null(_saved);
        vm.UninstallBelowText = " ";             // blank counts as off (approved design)
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(("", null), (_saved!.UninstallBelow, vm.Error));
        vm.UninstallBelowText = "5.0";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("5.0", _saved!.UninstallBelow);
    }

    [Fact]
    public async Task Edit_without_file_changes_keeps_everything_and_flags_metadata_only()
    {
        var vm = Make(Stored());
        vm.SilentArgs = "/VERYSILENT";
        await vm.SaveCommand.ExecuteAsync(null);
        var edit = _saved!.Edit!;
        Assert.False(edit.FilesChanged);
        Assert.Null(_saved.InstallerPath);
        Assert.Equal(("setup.exe", "pre.cmd"), (edit.Kept.Installer, edit.Kept.PreScript));
        Assert.Equal(new[] { "a.ini", "sub/b.txt" }, edit.Kept.Extras);
        Assert.Equal(new[] { "d.pdf" }, edit.Kept.Docs);
    }

    [Fact]
    public async Task Replacing_and_removing_rows_marks_files_changed()
    {
        var vm = Make(Stored());
        var a = vm.ExistingFiles.Single(r => r.Name == "a.ini");
        _nextFile = @"D:\n\a.ini";
        a.ReplaceCommand.Execute(null);
        vm.ExistingFiles.Single(r => r.Name == "d.pdf").RemoveCommand.Execute(null);
        await vm.SaveCommand.ExecuteAsync(null);
        var d = _saved!;
        Assert.True(d.Edit!.FilesChanged);
        Assert.Equal(new[] { @"D:\n\a.ini" }, d.ExtraFiles);
        Assert.Equal(new[] { "sub/b.txt" }, d.Edit.Kept.Extras);
        Assert.Empty(d.Edit.Kept.Docs);
        Assert.Equal("→ a.ini", a.ReplacementName);
        a.KeepCommand.Execute(null);
        Assert.True(a.IsKeep);
    }

    [Fact]
    public async Task Keep_old_needs_a_new_installer_and_resets_when_it_is_dropped()
    {
        var vm = Make(Stored());
        _nextFile = @"D:\new.exe";
        vm.ExistingFiles[0].ReplaceCommand.Execute(null);
        Assert.True(vm.KeepOldEnabled);
        vm.KeepOld = true;
        vm.ExistingFiles[0].KeepCommand.Execute(null);
        Assert.False(vm.KeepOldEnabled);
        Assert.False(vm.KeepOld);
        Assert.Null(vm.InstallerPath);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.False(_saved!.Edit!.FilesChanged);
    }

    [Fact]
    public async Task Extra_folder_is_listed_with_relative_paths()
    {
        var dir = Path.Combine(Path.GetTempPath(), "SI_vm_" + Guid.NewGuid().ToString("N"), "Cấu hình");
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        File.WriteAllText(Path.Combine(dir, "sub", "y.cfg"), "y");
        try
        {
            var vm = new PackageEditorViewModel(Stored(), () => null, () => _nextFiles, d => Task.FromResult(_saved = d), () => { },
                pickFolder: () => dir);
            vm.AddExtraFolderCommand.Execute(null);
            vm.AddExtraFolderCommand.Execute(null); // same folder twice is ignored
            await vm.SaveCommand.ExecuteAsync(null);
            Assert.Equal("Cấu hình/sub/y.cfg", Assert.Single(_saved!.ExtraEntries!).Rel);
            Assert.True(_saved.Edit!.FilesChanged);
        }
        finally { Directory.Delete(Path.GetDirectoryName(dir)!, true); }
    }

    [Fact]
    public void Data_copy_is_off_unless_ticked_and_needs_a_file_list()
    {
        var vm = Make(Stored());
        Assert.False(vm.DataEnabled);
        vm.SaveCommand.Execute(null);
        Assert.Null(_saved!.Data);

        vm.DataEnabled = true;
        vm.DataTargetDir = @"C:\QLVBDH\Config";
        vm.SaveCommand.Execute(null);
        Assert.Equal("Nhập ít nhất một file cần chép", vm.Error);

        vm.DataFilesText = "{DonVi}.txt => config.txt\r\n\n huongdan.pdf ";
        vm.SaveCommand.Execute(null);
        Assert.Equal(new[] { "{DonVi}.txt => config.txt", "huongdan.pdf" }, _saved!.Data!.Files);

        var again = Make(Stored() with { Data = _saved.Data });
        Assert.True(again.DataEnabled);
        Assert.Equal("{DonVi}.txt => config.txt\nhuongdan.pdf", again.DataFilesText);
        Assert.Contains(@"DuLieu\p", again.DataFolderHint);
    }

    [Fact]
    public void Display_name_is_plain_text_and_old_regexes_survive_untouched()
    {
        var vm = Make(Stored() with { Detect = new DetectRule(null, @"(?<![A-Za-z0-9])Notepad\+\+(?![A-Za-z])") });
        Assert.Equal("Notepad++", vm.DisplayNameText);
        vm.DisplayNameText = "LibreOffice ";
        Assert.Equal("(?<![A-Za-z0-9])LibreOffice(?![A-Za-z])", vm.DisplayNameRegex);
        vm.DisplayNameText = "";
        Assert.Null(vm.DisplayNameRegex);

        var old = Make(Stored() with { Detect = new DetectRule(null, "^Bit4id") });
        Assert.Equal("^Bit4id", old.DisplayNameText);
        Assert.Equal("^Bit4id", old.DisplayNameRegex);
    }

    [Fact]
    public void Typed_script_content_is_saved_as_a_cmd_file()
    {
        var vm = Make();
        _nextFile = @"D:\setup.exe"; vm.PickInstallerCommand.Execute(null);
        vm.Name = "App"; vm.Id = "app"; vm.Version = "1.0";
        vm.PreScript.Text = "@echo off" + "\r\n" + @"reg import ""..\installer\key.reg""";
        vm.ScriptTimeoutText = "600";
        vm.SaveCommand.Execute(null);
        var path = _saved!.PreScriptPath;
        Assert.NotNull(path);
        Assert.EndsWith("truoc-cai.cmd", path);
        Assert.Contains("reg import", File.ReadAllText(path!));
    }

    [Theory]
    [InlineData("@echo off\r\nreg add HKLM", ".cmd")]
    [InlineData("$f = 1\r\nGet-Process rustdesk", ".ps1")]
    [InlineData("Stop-Service RustDesk -ErrorAction SilentlyContinue", ".ps1")]
    [InlineData("echo hello", ".cmd")]
    public void Inline_script_extension_is_detected(string text, string ext)
    {
        var vm = Make();
        _nextFile = @"D:\setup.exe"; vm.PickInstallerCommand.Execute(null);
        vm.Name = "App"; vm.Id = "app"; vm.Version = "1.0"; vm.ScriptTimeoutText = "600";
        vm.PostScript.Text = text;
        vm.SaveCommand.Execute(null);
        Assert.EndsWith("sau-cai" + ext, _saved!.PostScriptPath);
    }

    [Fact]
    public void A_powershell_script_is_written_with_a_bom_so_windows_powershell_reads_vietnamese()
    {
        var vm = Make();
        _nextFile = @"D:\setup.exe"; vm.PickInstallerCommand.Execute(null);
        vm.Name = "App"; vm.Id = "app"; vm.Version = "1.0"; vm.ScriptTimeoutText = "600";
        vm.PostScript.Text = "$newName = \"Phần mềm Kế toán\"\r\nWrite-Output $newName";
        vm.SaveCommand.Execute(null);
        var bytes = File.ReadAllBytes(_saved!.PostScriptPath!);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);   // PowerShell 5.1 reads a BOM-less file as ANSI
        Assert.Contains("Phần mềm Kế toán", File.ReadAllText(_saved.PostScriptPath!));
    }

    [Fact]
    public async Task Picking_a_script_as_installer_makes_a_script_package()
    {
        var vm = Make();
        _nextFile = @"D:\Dự án 1\cai-dat.ps1";
        vm.PickInstallerCommand.Execute(null);
        Assert.Equal((InstallerType.Script, InstallerKind.Script, ""), (vm.Type, vm.Kind, vm.SilentArgs));
        Assert.Null(vm.KindWarning);

        vm.Name = "Cấu hình máy"; vm.Id = "cau-hinh"; vm.Version = "1.0";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal((InstallerType.Script, _nextFile), (_saved!.Type, _saved.InstallerPath));
    }

    [Fact]
    public async Task One_typed_script_without_installer_becomes_the_package()
    {
        var vm = Make();
        vm.Name = "Cấu hình máy"; vm.Id = "cau-hinh"; vm.Version = "1.0";
        vm.PostScript.Text = @"reg add HKLM\SOFTWARE\X /v A /t REG_DWORD /d 1 /f";
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Null(vm.Error);
        Assert.Equal(InstallerType.Script, _saved!.Type);
        Assert.Equal("sau-cai.cmd", Path.GetFileName(_saved.InstallerPath));
        Assert.Null(_saved.PostScriptPath);                       // promoted, not also run as a hook
        Assert.Equal("", _saved.SilentArgs);
    }

    [Fact]
    public async Task Two_scripts_without_installer_are_ambiguous()
    {
        var vm = Make();
        vm.Name = "A"; vm.Id = "a"; vm.Version = "1.0";
        vm.PreScript.Text = "echo truoc"; vm.PostScript.Text = "echo sau";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(PackageEditorViewModel.NoInstaller, vm.Error);
        Assert.Null(_saved);
    }

    const string Vgca = "@echo off\r\nreg add \"HKCU\\Software\\VGCA\\Sign\" /v USETSA /t REG_SZ /d True /f";

    static PackageEntry WithScripts() => Stored() with
    {
        PreScript = null, PostScript = "sau-cai.cmd", ScriptTimeoutSec = 120,
        Scripts = new ScriptTexts(null, null, Vgca, null),
    };

    [Fact]
    public async Task Reopened_script_is_shown_locked_and_kept_when_untouched()
    {
        var vm = Make(WithScripts());
        Assert.Equal((Vgca, true, false), (vm.PostScript.Text, vm.PostScript.IsLocked, vm.PostScript.IsEditing));
        Assert.False(vm.PreScript.IsLocked);                      // empty slot: type straight in
        Assert.Equal("120", vm.ScriptTimeoutText);               // the stored timeout, not the default

        await vm.SaveCommand.ExecuteAsync(null);
        Assert.False(_saved!.Edit!.FilesChanged);
        Assert.Equal("sau-cai.cmd", _saved.Edit.Kept.PostScript);
        Assert.Null(_saved.PostScriptPath);
    }

    [Fact]
    public async Task Sua_then_Xong_replaces_the_script_and_Huy_restores_it()
    {
        var vm = Make(WithScripts());
        var box = vm.PostScript;
        box.EditCommand.Execute(null);
        Assert.Equal((false, true), (box.IsLocked, box.IsEditing));
        box.Text = "echo khac";
        box.CancelCommand.Execute(null);
        Assert.Equal((Vgca, true), (box.Text, box.IsLocked));

        box.EditCommand.Execute(null); box.Text = "";
        box.DoneCommand.Execute(null);                            // Xong with nothing typed = Hủy, never a silent delete
        Assert.Equal(Vgca, box.Text);

        box.EditCommand.Execute(null); box.Text = "echo moi";
        box.DoneCommand.Execute(null);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.True(_saved!.Edit!.FilesChanged);
        Assert.Equal("echo moi", File.ReadAllText(_saved.PostScriptPath!));
        Assert.Null(_saved.Edit.Kept.PostScript);
    }

    [Fact]
    public async Task Xoa_removes_the_stored_script()
    {
        var vm = Make(WithScripts());
        vm.PostScript.ClearCommand.Execute(null);
        Assert.Equal(("", false), (vm.PostScript.Text, vm.PostScript.IsLocked));
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.True(_saved!.Edit!.FilesChanged);
        Assert.Null(_saved.PostScriptPath);
        Assert.Null(_saved.Edit.Kept.PostScript);
    }

    [Fact]
    public async Task Older_package_shows_a_note_and_keeps_its_file_until_rewritten()
    {
        var vm = Make(Stored());                                 // pre.cmd stored before contents were kept
        Assert.True(vm.PreScript.ShowPlaceholder);
        Assert.Contains("pre.cmd", vm.PreScript.PlaceholderText);

        vm.PreScript.EditCommand.Execute(null);
        Assert.False(vm.PreScript.ShowPlaceholder);
        vm.PreScript.Text = "echo viet lai";
        vm.PreScript.DoneCommand.Execute(null);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("echo viet lai", File.ReadAllText(_saved!.PreScriptPath!));
        Assert.Null(_saved.Edit!.Kept.PreScript);
    }

    [Fact]
    public async Task Picked_file_is_loaded_locked_and_keeps_its_extension()
    {
        var dir = Path.Combine(Path.GetTempPath(), "SI_pick_" + Guid.NewGuid().ToString("N"), "Dự án 1");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "cau-hinh.ps1");
        File.WriteAllText(file, "reg add HKCU\\Software\\X /f");   // reads like cmd, but the file says PowerShell
        try
        {
            var vm = Make();
            _nextFile = file;
            vm.PostScript.PickFileCommand.Execute(null);
            Assert.Equal(("reg add HKCU\\Software\\X /f", true), (vm.PostScript.Text, vm.PostScript.IsLocked));

            _nextFile = @"D:\setup.exe"; vm.PickInstallerCommand.Execute(null);
            vm.Name = "A"; vm.Id = "a"; vm.Version = "1.0";
            await vm.SaveCommand.ExecuteAsync(null);
            Assert.Equal("sau-cai.ps1", Path.GetFileName(_saved!.PostScriptPath));
        }
        finally { Directory.Delete(Path.GetDirectoryName(dir)!, true); }
    }

    [Fact]
    public async Task Script_package_shows_its_main_script_and_editing_it_replaces_the_installer()
    {
        var e = Stored() with
        {
            InstallerType = InstallerType.Script, InstallerFile = "sau-cai.cmd", PreScript = null,
            Scripts = new ScriptTexts("echo chinh", null, null, null),
        };
        var vm = Make(e);
        Assert.Equal(("echo chinh", true), (vm.PostScript.Text, vm.PostScript.IsLocked));

        vm.PostScript.EditCommand.Execute(null); vm.PostScript.Text = "echo chinh moi"; vm.PostScript.DoneCommand.Execute(null);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(InstallerType.Script, _saved!.Type);
        Assert.Equal("echo chinh moi", File.ReadAllText(_saved.InstallerPath!));
        Assert.Null(_saved.PostScriptPath);                       // the main script, not an extra hook
        Assert.True(_saved.Edit!.FilesChanged);
    }

    [Fact]
    public async Task Install_order_defaults_to_normal_loads_from_the_package_and_reaches_the_draft()
    {
        Assert.Equal(InstallOrder.Normal, Make().InstallOrder);
        Assert.Equal(3, Make().InstallOrders.Count);
        var vm = Make(Stored() with { Order = InstallOrder.First });
        Assert.Equal(InstallOrder.First, vm.InstallOrder);
        vm.InstallOrder = InstallOrder.Last;
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(InstallOrder.Last, _saved!.Order);
    }

    [Fact]
    public void An_empty_script_folds_to_one_line_until_opened_or_filled()
    {
        var empty = new ScriptBox("Script trước khi cài", "pre", () => null, _ => { });
        Assert.Equal((true, false), (empty.IsFolded, empty.ShowBox));
        empty.OpenCommand.Execute(null);                            // "Viết…"
        Assert.Equal((false, true), (empty.IsFolded, empty.ShowBox));

        var stored = new ScriptBox("Script sau khi cài", "post", () => null, _ => { }, original: "Write-Host ok");
        Assert.Equal((false, true), (stored.IsFolded, stored.ShowBox)); // content always shows
    }
}
