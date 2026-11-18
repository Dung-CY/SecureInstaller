using Installer.Core.Model;
using Installer.Core.Vault;

namespace Installer.Core.Tests.Vault;

public class GuestModeTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "SI_guest_" + Guid.NewGuid().ToString("N"), "Dự án 1");
    static readonly DateTimeOffset T0 = new(2026, 11, 18, 9, 0, 0, TimeSpan.Zero);

    public GuestModeTests() => VaultStore.Create(_root, "admin", "pw-1");
    public void Dispose() { try { Directory.Delete(Path.GetDirectoryName(_root)!, true); } catch { } }

    VaultAdmin Admin() => new(VaultStore.Open(_root).Unlock("admin", "pw-1", T0));

    [Fact]
    public void Guest_is_off_by_default()
    {
        var store = VaultStore.Open(_root);
        Assert.False(store.GuestEnabled);
        Assert.Throws<GuestDisabledException>(() => store.UnlockGuest());
    }

    [Fact]
    public void Enabled_guest_opens_the_catalog_but_is_never_admin()
    {
        Admin().SetGuest(true);
        var store = VaultStore.Open(_root);
        Assert.True(store.GuestEnabled);

        var g = store.UnlockGuest();
        Assert.True(g.IsGuest);
        Assert.False(g.IsAdmin);
        Assert.Null(g.SigningPrivateKey);
        Assert.Equal("Khách", g.Username);
        Assert.NotNull(g.Catalog);
        Assert.Throws<NotAdminException>(() => new VaultAdmin(g));   // a guest can never edit the vault
    }

    [Fact]
    public void Disabling_removes_the_wrap_from_vault_meta()
    {
        Admin().SetGuest(true);
        Admin().SetGuest(false);
        var store = VaultStore.Open(_root);
        Assert.Null(store.Meta.GuestWrappedVkB64);
        Assert.Throws<GuestDisabledException>(() => store.UnlockGuest());
    }

    [Fact]
    public void Guest_survives_other_meta_writes()
    {
        Admin().SetGuest(true);
        var store = VaultStore.Open(_root);
        Assert.Throws<BadCredentialsException>(() => store.Unlock("admin", "wrong", T0));   // lockout counter rewrites vault.meta
        Admin().AddUser("nv01", "pw-n", UserRole.User);
        Assert.True(VaultStore.Open(_root).GuestEnabled);
    }
}
