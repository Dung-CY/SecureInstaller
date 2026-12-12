using Installer.App.ViewModels;
using Installer.Core;
using Installer.Core.Model;

namespace Installer.App.Tests;

public class MainViewModelTests
{
    static Catalog Cat() => Catalog.Empty() with
    {
        Version = 7,
        UpdatedAt = new DateTimeOffset(2026, 11, 11, 12, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 11, 11, 12, 0, 0)))
    };

    [Fact]
    public void VaultInfo_and_ReadOnlyNotice_text()
    {
        var vm = new MainViewModel();
        Assert.Null(vm.VaultInfo);
        vm.SetVault(Cat(), readOnly: true);
        Assert.Equal("Kho phiên bản 7 · cập nhật 11/11/2026", vm.VaultInfo);
        Assert.Equal(Strings.ReadOnlyNotice, vm.ReadOnlyNotice);
        vm.SetVault(Cat(), readOnly: false);
        Assert.Null(vm.ReadOnlyNotice);
    }

    [Fact]
    public void VaultInfo_is_culture_invariant()
    {
        var old = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            var vm = new MainViewModel();
            vm.SetVault(Cat(), false);
            Assert.Equal("Kho phiên bản 7 · cập nhật 11/11/2026", vm.VaultInfo);
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = old; }
    }

    static PackageEntry Pkg() => new("x", "x", "1.0", InstallerType.Zip, "a.zip", "", null, 60,
        new DetectRule(null, "x"), new(), new(), new(), "b.enc", "00", "AA==");

    [Fact]
    public async Task Close_blocked_while_queue_running()
    {
        var main = new MainViewModel();
        Assert.Null(main.CloseBlockedMessage);
        var tcs = new TaskCompletionSource<Installer.Core.Install.InstallOutcome>();
        var q = new QueueInstallViewModel("Cài đặt", new[] { Pkg(), Pkg() }, (_, _, _) => tcs.Task, () => { });
        main.NavigateTo(q);
        Assert.Equal("Đang cài đặt. Vui lòng đợi hoặc bấm Hủy trước khi thoát.", main.CloseBlockedMessage);
        tcs.SetResult(new(Installer.Core.Install.InstallStatus.Success, 0, "ok"));
        await q.Completion;
        Assert.Null(main.CloseBlockedMessage);

        var gate = new TaskCompletionSource<Installer.Core.Install.InstallOutcome>();
        var u = new QueueInstallViewModel("Gỡ cài đặt", new[] { Pkg() }, (_, _, _) => gate.Task, () => { }, "Đang gỡ");
        main.NavigateTo(u);
        Assert.Equal("Đang gỡ cài đặt. Vui lòng đợi hoặc bấm Hủy trước khi thoát.", main.CloseBlockedMessage);
        gate.SetResult(new(Installer.Core.Install.InstallStatus.Success, 0, "ok"));
        await u.Completion;
        Assert.Null(main.CloseBlockedMessage);
    }

    [Fact]
    public async Task Logout_is_blocked_while_a_queue_runs_and_free_again_when_it_is_done()
    {
        var ended = 0;
        var main = new MainViewModel { EndSession = () => ended++ };
        var changes = 0;
        main.LogoutCommand.CanExecuteChanged += (_, _) => changes++;
        Assert.True(main.LogoutCommand.CanExecute(null));

        var gate = new TaskCompletionSource<Installer.Core.Install.InstallOutcome>();
        var q = new QueueInstallViewModel("Cài đặt", new[] { Pkg() }, (_, _, _) => gate.Task, () => { });
        main.NavigateTo(q);
        Assert.False(main.LogoutCommand.CanExecute(null));
        main.BackgroundQueue = q;                       // minimised: the queue still blocks from another screen
        main.NavigateTo(new NoticeViewModel("x"));
        Assert.False(main.LogoutCommand.CanExecute(null));
        main.LogoutCommand.Execute(null);               // a click that slips through does nothing
        Assert.Equal(0, ended);

        changes = 0;
        var tips = 0;
        main.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.CloseBlockedMessage)) tips++; };
        gate.SetResult(new(Installer.Core.Install.InstallStatus.Success, 0, "ok"));
        await q.Completion;
        Assert.True(changes > 0 && tips > 0);           // the button and its tooltip follow without a click anywhere
        Assert.True(main.LogoutCommand.CanExecute(null));
        main.LogoutCommand.Execute(null);
        Assert.Equal(1, ended);
    }

    [Fact]
    public async Task Logout_is_blocked_while_the_admin_screen_is_busy()
    {
        var main = new MainViewModel();
        var admin = new AdminViewModel(new FakeServerAdmin(), () => null, () => null, _ => true, () => { }, deferLoad: true);
        await admin.InitialLoad;
        main.NavigateTo(admin);
        var changes = 0;
        main.LogoutCommand.CanExecuteChanged += (_, _) => changes++;
        admin.IsBusy = true;
        Assert.False(main.LogoutCommand.CanExecute(null));
        admin.IsBusy = false;
        Assert.True(main.LogoutCommand.CanExecute(null));
        Assert.Equal(2, changes);
    }

    static async Task<AdminViewModel> LoadedAdmin()
    {
        var admin = new AdminViewModel(new FakeServerAdmin(), () => null, () => null, _ => true, () => { }, deferLoad: true);
        await admin.InitialLoad;
        return admin;
    }

    [Fact]
    public async Task A_busy_screen_left_through_the_side_panel_still_blocks_until_it_is_done()
    {
        var main = new MainViewModel();
        var admin = await LoadedAdmin();
        main.NavigateTo(admin);
        admin.IsBusy = true;
        main.NavigateTo(new NoticeViewModel("trang khác"));
        Assert.Equal("Đang xử lý. Vui lòng đợi trước khi thoát.", main.CloseBlockedMessage);
        Assert.False(main.LogoutCommand.CanExecute(null));

        main.NavigateTo(admin);                         // back on it and away again: still one busy screen
        main.NavigateTo(new NoticeViewModel("trang khác"));
        var changes = 0;
        main.LogoutCommand.CanExecuteChanged += (_, _) => changes++;
        admin.IsBusy = false;
        Assert.Equal(1, changes);
        Assert.Null(main.CloseBlockedMessage);
        Assert.True(main.LogoutCommand.CanExecute(null));

        admin.IsBusy = true;                            // done: the main window no longer listens to it
        Assert.Equal(1, changes);
        Assert.Null(main.CloseBlockedMessage);
    }

    [Fact]
    public void The_first_load_of_the_admin_screen_does_not_block()
    {
        using var gate = new ManualResetEventSlim(false);
        var main = new MainViewModel();
        var admin = new AdminViewModel(new FakeServerAdmin { CatalogGate = gate }, () => null, () => null, _ => true, () => { }, deferLoad: true);
        main.NavigateTo(admin);
        Assert.True(admin.IsBusy);
        Assert.Null(main.CloseBlockedMessage);          // reads only: nothing to lose
        gate.Set();
    }

    [Fact]
    public async Task A_password_change_under_way_blocks_and_cannot_be_left()
    {
        using var gate = new ManualResetEventSlim(false);
        var main = new MainViewModel();
        var backs = 0;
        var vm = new ChangePasswordViewModel("sadmin", (_, _) => { gate.Wait(TimeSpan.FromSeconds(5)); return null; }, () => backs++) { Current = "cu", Next = "moi", Confirm = "moi" };
        main.NavigateTo(vm);
        Assert.Null(main.CloseBlockedMessage);
        var save = vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Đang đổi mật khẩu. Vui lòng đợi trước khi thoát.", main.CloseBlockedMessage);
        Assert.False(main.LogoutCommand.CanExecute(null));
        Assert.False(vm.BackCommand.CanExecute(null));   // the forced change logs out on "Quay lại"
        main.NavigateTo(new NoticeViewModel("trang khác"));
        Assert.False(main.LogoutCommand.CanExecute(null));
        gate.Set();
        await save;
        Assert.Null(main.CloseBlockedMessage);
        Assert.True(vm.BackCommand.CanExecute(null));
    }

    [Fact]
    public async Task The_guest_switch_waits_for_the_admin_command_that_runs()
    {
        var b = new FakeServerAdmin();
        var admin = new AdminViewModel(b, () => null, () => null, _ => true, () => { }, deferLoad: true);
        await admin.InitialLoad;
        admin.IsBusy = true;
        admin.GuestEnabled = true;                      // a second write ending first would clear IsBusy under the first
        Assert.False(admin.GuestEnabled);
        Assert.False(b.GuestEnabled);
        Assert.True(admin.IsBusy);
    }
}
