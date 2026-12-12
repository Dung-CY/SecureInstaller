using System.IO;
using Installer.App.ViewModels;
using Installer.Core.Vault;

namespace Installer.App.Tests;

/// <summary>"Đăng xuất" with the vault in a folder: the session lock goes at once and nothing of the old session stays on screen.</summary>
public class FolderLogoutTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "SI_logout_" + Guid.NewGuid().ToString("N"), "Dự án 1");
    public FolderLogoutTests() => VaultStore.Create(_root, "admin", "pw-1234");
    public void Dispose() { try { Directory.Delete(Path.GetDirectoryName(_root)!, true); } catch { } }

    [Fact]
    public async Task Logout_frees_the_lock_so_another_machine_can_log_in()
    {
        var app = new AppServices(_root);
        var session = VaultStore.Open(_root).Unlock("admin", "pw-1234", DateTimeOffset.UtcNow);
        Assert.Null(app.Admit(session));
        var other = new SessionLocks(_root);
        Assert.NotNull(other.TryAcquire("admin", "PC2", "MAY-KHAC", DateTimeOffset.UtcNow));   // refused: live on this machine

        app.Logout();
        await app.Ending;
        var login = Assert.IsType<LoginViewModel>(app.Main.Current);
        Assert.Equal(("", "", (string?)null), (login.Username, login.Password, login.Error));
        Assert.Empty(other.Active(DateTimeOffset.UtcNow));
        Assert.Null(other.TryAcquire("admin", "PC2", "MAY-KHAC", DateTimeOffset.UtcNow));

        app.Shutdown();                                  // closing afterwards leaves the other machine's lock alone
        Assert.Equal("PC2", Assert.Single(other.Active(DateTimeOffset.UtcNow)).Machine);
    }

    [Fact]
    public void Logging_in_again_at_once_keeps_the_new_lock()
    {
        var app = new AppServices(_root);
        var session = VaultStore.Open(_root).Unlock("admin", "pw-1234", DateTimeOffset.UtcNow);
        Assert.Null(app.Admit(session));
        app.Logout();
        Assert.Null(app.Admit(session));                 // waits for the release still running, which would delete this lock
        Assert.True(app.Ending.IsCompleted);
        Assert.Single(new SessionLocks(_root).Active(DateTimeOffset.UtcNow));
        app.Shutdown();
        Assert.Empty(new SessionLocks(_root).Active(DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task A_login_that_fails_while_the_machine_is_prepared_frees_the_lock()
    {
        var app = new AppServices(_root) { Prepare = _ => throw new InvalidOperationException("boom") };
        var login = Assert.IsType<LoginViewModel>(app.Main.Current);
        login.Username = "admin"; login.Password = "pw-1234";
        await login.LoginCommand.ExecuteAsync(null);
        await app.Ending;
        Assert.Equal((Installer.Core.Strings.Unexpected, "admin", false), (login.Error, login.Username, login.IsBusy));
        Assert.Null(app.Main.ReadOnlyNotice);
        Assert.Empty(new SessionLocks(_root).Active(DateTimeOffset.UtcNow));
    }
}
