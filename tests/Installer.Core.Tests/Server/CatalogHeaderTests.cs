using Installer.Core.Crypto;
using Installer.Core.Model;
using Installer.Core.Server;
using Installer.Core.Vault;

namespace Installer.Core.Tests.Server;

public class CatalogHeaderTests
{
    static PackageEntry Pkg(string id) =>
        new(id, id, "1.0", InstallerType.Exe, "a.exe", "/S", null, 600, new DetectRule(null, "^x"), new(), new(), new(), "b", "s", "secret");

    [Fact] public void Visibility_follows_role_and_flags()
    {   var p = Pkg("a") with { ForUnit = true };
        Assert.True(PackageVisibility.Visible(p, AccountRole.Centre));
        Assert.True(PackageVisibility.Visible(p, AccountRole.Unit));
        Assert.False(PackageVisibility.Visible(p, AccountRole.Guest));
        Assert.False(PackageVisibility.Visible(p with { Hidden = true }, AccountRole.Centre));
        Assert.True(PackageVisibility.Visible(p with { Hidden = true }, AccountRole.Admin)); }

    [Fact] public void A_signed_view_opens_for_its_role_and_never_carries_keys()
    {   var (priv, pub) = CatalogSigner.NewKeyPair();
        var c = Catalog.Empty() with { Version = 7, Units = new() { "LamThao" }, Packages = new() { Pkg("a") with { ForGuest = true }, Pkg("b") } };
        var (json, sig) = CatalogHeader.Sign(CatalogHeader.Build(c, Guid.NewGuid()), priv);
        var v = CatalogHeader.View(json, sig, c, AccountRole.Guest);
        Assert.Equal(new[] { "a" }, v.Packages.Select(p => p.Id));
        Assert.Equal("", v.Packages[0].KeyB64);
        var opened = CatalogHeader.Open(v, pub);
        Assert.Equal(7, opened.Version);
        Assert.Equal(new[] { "LamThao" }, opened.Units); }

    [Fact] public void An_entry_edited_after_signing_or_a_wrong_key_is_refused()
    {   var (priv, pub) = CatalogSigner.NewKeyPair();
        var c = Catalog.Empty() with { Packages = new() { Pkg("a") } };
        var (json, sig) = CatalogHeader.Sign(CatalogHeader.Build(c, Guid.NewGuid()), priv);
        var v = CatalogHeader.View(json, sig, c, AccountRole.Admin);
        CatalogHeader.Open(v, pub);
        var edited = v with { Packages = new() { v.Packages[0] with { SilentArgs = "/evil" } } };
        Assert.Throws<VaultTamperedException>(() => CatalogHeader.Open(edited, pub));
        Assert.Throws<VaultTamperedException>(() => CatalogHeader.Open(v, CatalogSigner.NewKeyPair().PublicSpki)); }

    [Fact] public void Bundles_keep_only_visible_items()
    {   var (priv, pub) = CatalogSigner.NewKeyPair();
        var c = Catalog.Empty() with
        {
            Packages = new() { Pkg("a") with { ForGuest = true }, Pkg("b") },
            Bundles = new()
            {
                new Bundle("x", "X", "", new() { new BundleItem("a"), new BundleItem("b") }),
                new Bundle("y", "Y", "", new() { new BundleItem("b") }),
            },
        };
        var (json, sig) = CatalogHeader.Sign(CatalogHeader.Build(c, Guid.NewGuid()), priv);
        var opened = CatalogHeader.Open(CatalogHeader.View(json, sig, c, AccountRole.Guest), pub);
        var b = Assert.Single(opened.Bundles!);
        Assert.Equal(new[] { "a" }, b.Items.Select(i => i.PackageId)); }
}
