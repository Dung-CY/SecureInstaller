using System.IO;
using Installer.App.ViewModels;
using Installer.Core;
using Installer.Core.Vault;

namespace Installer.App.Tests;

public class LoginViewModelTests : IDisposable
{
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "SI_apptest_" + Guid.NewGuid().ToString("N"));
    readonly DateTimeOffset _now = new(2026, 11, 10, 9, 0, 0, TimeSpan.Zero);

    sealed class FakeTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    public LoginViewModelTests() => Directory.CreateDirectory(_tmp);
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }

    LoginViewModel Make(Func<VaultStore> open, Action<VaultSession>? ok = null) =>
        new(open, s => { ok?.Invoke(s); return Task.CompletedTask; }, new FakeTime(_now));

    VaultStore NewVault() { VaultStore.Create(_tmp, "admin", "pw-1234"); return VaultStore.Open(_tmp); }

    [Fact]
    public async Task Login_success_invokes_onSuccess()
    {
        var store = NewVault();
        VaultSession? got = null;
        var vm = Make(() => store, s => got = s);
        vm.Username = "admin"; vm.Password = "pw-1234";
        await vm.LoginCommand.ExecuteAsync(null);
        Assert.NotNull(got);
        Assert.Equal("admin", got!.Username);
        Assert.Null(vm.Error);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task Login_bad_password_sets_error_text()
    {
        var store = NewVault();
        var vm = Make(() => store);
        vm.Username = "admin"; vm.Password = "wrong";
        await vm.LoginCommand.ExecuteAsync(null);
        Assert.Equal(Strings.BadCredentials, vm.Error);
        Assert.Equal(("admin", "", false), (vm.Username, vm.Password, vm.IsBusy));   // back on the form, the name kept
    }

    [Fact]
    public async Task Login_locked_shows_until_time()
    {
        var store = NewVault();
        var vm = Make(() => store);
        vm.Username = "admin"; vm.Password = "wrong";
        for (int i = 0; i < 6; i++) { vm.Password = "wrong"; await vm.LoginCommand.ExecuteAsync(null); }
        var until = _now + TimeSpan.FromMinutes(15);
        Assert.Equal(string.Format(Strings.AccountLocked, until.ToLocalTime()), vm.Error);
    }

    [Fact]
    public async Task Login_missing_vault_shows_VaultNotFound()
    {
        var vm = Make(() => VaultStore.Open(Path.Combine(_tmp, "nope")));
        vm.Username = "a"; vm.Password = "b";
        await vm.LoginCommand.ExecuteAsync(null);
        Assert.Equal(Strings.VaultNotFound, vm.Error);
    }

    [Fact]
    public void Login_vm_does_not_expose_fingerprint()
    {
        var vm = Make(() => NewVault());
        Assert.Null(typeof(LoginViewModel).GetProperty("VaultFingerprint"));
        Assert.Null(typeof(LoginViewModel).GetProperty("FingerprintText"));
    }

    [Fact]
    public async Task OnSuccess_throwing_sets_error_not_crash()
    {
        var store = NewVault();
        var vm = Make(() => store, _ => throw new InvalidOperationException("boom"));
        vm.Username = "admin"; vm.Password = "pw-1234";
        await vm.LoginCommand.ExecuteAsync(null);
        Assert.Equal(Installer.Core.Strings.Unexpected, vm.Error);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task Password_cleared_after_attempt()
    {
        var store = NewVault();
        var vm = Make(() => store);
        vm.Username = "admin"; vm.Password = "wrong";
        await vm.LoginCommand.ExecuteAsync(null);
        Assert.Equal("", vm.Password);
        vm.Password = "pw-1234";
        await vm.LoginCommand.ExecuteAsync(null);
        Assert.Equal("", vm.Password);
    }

    [Fact]
    public async Task Admit_refusal_shows_its_message_and_does_not_enter()
    {
        var store = NewVault();
        var entered = false;
        var vm = new LoginViewModel(() => store, _ => { entered = true; return Task.CompletedTask; }, new FakeTime(_now), _ => "Tài khoản đang mở trên máy khác");
        vm.Username = "admin"; vm.Password = "pw-1234";
        await vm.LoginCommand.ExecuteAsync(null);
        Assert.False(entered);
        Assert.Equal("Tài khoản đang mở trên máy khác", vm.Error);
    }

    [Fact]
    public async Task Guest_button_follows_the_vault_and_enters_as_guest()
    {
        var store = NewVault();
        Assert.False(Make(() => store).GuestAvailable);

        new VaultAdmin(store.Unlock("admin", "pw-1234", _now)).SetGuest(true);
        VaultSession? got = null;
        var vm = Make(() => VaultStore.Open(_tmp), s => got = s);
        await vm.Connecting;
        Assert.True(vm.GuestAvailable);
        await vm.GuestLoginCommand.ExecuteAsync(null);
        Assert.True(got!.IsGuest);
        Assert.False(got.IsAdmin);
    }

    [Fact]
    public async Task A_slow_vault_never_holds_up_the_login_screen()
    {
        new VaultAdmin(NewVault().Unlock("admin", "pw-1234", _now)).SetGuest(true);
        using var gate = new ManualResetEventSlim(false);
        var opens = 0;
        var vm = Make(() => { gate.Wait(TimeSpan.FromSeconds(3)); opens++; return VaultStore.Open(_tmp); });
        Assert.Equal(0, opens);                          // the screen is there, the share has not answered yet
        Assert.Equal((false, (string?)null), (vm.GuestAvailable, vm.VaultLine));
        var told = new List<string?>();
        vm.PropertyChanged += (_, e) => told.Add(e.PropertyName);

        vm.Username = "admin"; vm.Password = "pw-1234";
        var login = vm.LoginCommand.ExecuteAsync(null);  // pressed before it opened: waits for the same opening
        gate.Set();
        await login;
        Assert.Null(vm.Error);
        Assert.Equal(1, opens);
        Assert.Contains(nameof(vm.GuestAvailable), told);
        Assert.Contains(nameof(vm.VaultLine), told);
        Assert.StartsWith("Mã kho ", vm.VaultLine);
    }

    [Fact]
    public async Task A_vault_that_does_not_open_is_told_on_the_login_screen()
    {
        var vm = Make(() => VaultStore.Open(Path.Combine(_tmp, "nope")));
        await vm.Connecting;
        Assert.Equal(Strings.VaultNotFound, vm.Error);
    }

    [Fact]
    public async Task A_guest_login_drops_a_typed_password()
    {
        var vm = Make(NewVault);                         // guest mode is off: the form comes back
        vm.Username = "admin"; vm.Password = "pw-1234";
        await vm.GuestLoginCommand.ExecuteAsync(null);
        Assert.Equal((Strings.GuestDisabled, "admin", ""), (vm.Error, vm.Username, vm.Password));
    }

    /// <summary>"✓" done, "›" under way, "·" still to come.</summary>
    internal static string Steps(LoginViewModel vm) =>
        string.Join(" ", vm.Card!.Steps!.Select(s => (s.IsDone ? "✓" : s.IsCurrent ? "›" : "·") + s.Text));

    [Fact]
    public async Task A_folder_login_shows_its_two_steps_as_they_happen()
    {
        var store = NewVault();
        var seen = new List<string>();
        LoginViewModel vm = null!;
        vm = new LoginViewModel(() => store, async _ => { seen.Add(Steps(vm)); await Task.Yield(); seen.Add(vm.IsBusy.ToString()); }, new FakeTime(_now),
            _ => { seen.Add(Steps(vm)); return null; });
        Assert.False(vm.IsBusy);
        vm.Username = "admin"; vm.Password = "pw-1234";
        await vm.LoginCommand.ExecuteAsync(null);
        Assert.Equal(new[] { "›Kiểm tra tài khoản ·Chuẩn bị thông tin máy", "✓Kiểm tra tài khoản ›Chuẩn bị thông tin máy", "True" }, seen);
        Assert.Equal("Đang vào hệ thống…", vm.Card!.Title);
        Assert.False(vm.IsBusy);
    }
}
