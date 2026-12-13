using Installer.Core.Crypto;
using Installer.Core.Drivers;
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
        Assert.True(PackageVisibility.Visible(p with { Hidden = true }, AccountRole.Admin));
        // linked to a scanner driver: every account may fetch it with the driver
        var c = Catalog.Empty() with { Drivers = new() { new("drv-1", "S", "Image", null, null, new(), new(), "00", "MS", ScanAppId: "a") } };
        Assert.True(PackageVisibility.Visible(p with { Hidden = true }, AccountRole.Guest, c)); }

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

    static DriverInfo Drv(string id) =>
        new(id, "Canon LBP2900", "Printer", "Canon", "07/12/2013,3.30.0.0", new() { @"USBPRINT\CanonLBP2900287A" },
            new() { "Canon LBP2900" }, "abcdef", "Microsoft Windows Hardware Compatibility Publisher");

    [Fact] public void Drivers_round_trip_through_header()
    {   var (priv, pub) = CatalogSigner.NewKeyPair();
        var c = Catalog.Empty() with { Packages = new() { Pkg("drv-abc") with { Hidden = true } }, Drivers = new() { Drv("drv-abc") } };
        var (json, sig) = CatalogHeader.Sign(CatalogHeader.Build(c, Guid.NewGuid()), priv);
        var opened = CatalogHeader.Open(CatalogHeader.View(json, sig, c, AccountRole.Centre), pub);
        var d = Assert.Single(opened.Drivers!);
        Assert.Equal("drv-abc", d.PackageId);
        Assert.Equal(new[] { @"USBPRINT\CanonLBP2900287A" }, d.HardwareIds); }

    [Fact] public void Header_without_drivers_has_no_drivers_key()
    {   var (json, _) = CatalogHeader.Sign(CatalogHeader.Build(Catalog.Empty(), Guid.NewGuid()), CatalogSigner.NewKeyPair().PrivatePkcs8);
        Assert.DoesNotContain("\"drivers\"", json);
        Assert.DoesNotContain("\"drivers\"", System.Text.Json.JsonSerializer.Serialize(Catalog.Empty(), Json.Options)); }

    [Fact] public void Driver_package_visible_to_guest_role()
    {   var p = Pkg(DriverIds.For("ABCDEF0123456789")) with { Hidden = true };
        Assert.Equal("drv-abcdef012345", p.Id);
        var c = Catalog.Empty() with { Packages = new() { p, Pkg("other") with { Hidden = true } }, Drivers = new() { Drv(p.Id) } };
        Assert.True(PackageVisibility.Visible(p, AccountRole.Guest, c));
        Assert.True(PackageVisibility.Visible(p, AccountRole.Unit, c));
        Assert.False(PackageVisibility.Visible(c.Packages[1], AccountRole.Guest, c));
        Assert.False(PackageVisibility.Visible(p, AccountRole.Guest, null));
        Assert.Equal(new[] { p.Id }, CatalogHeader.View("{}", "", c, AccountRole.Guest).Packages.Select(x => x.Id)); }
}
