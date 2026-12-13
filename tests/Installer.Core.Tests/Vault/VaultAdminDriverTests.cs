using Installer.Core.Errors;
using Installer.Core.Model;
using Installer.Core.Tests.Drivers;
using Installer.Core.Tests.TestData;
using Installer.Core.Vault;

namespace Installer.Core.Tests.Vault;

public class VaultAdminDriverTests : IDisposable
{
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "SI_test_" + Guid.NewGuid().ToString("N"));
    static readonly DateTimeOffset T0 = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);

    public VaultAdminDriverTests() => Directory.CreateDirectory(_tmp);
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }

    (string root, VaultAdmin a) NewVault()
    {
        var root = Path.Combine(_tmp, "Kho Dự án");
        VaultStore.Create(root, "admin", "pw-1");
        return (root, new VaultAdmin(VaultStore.Open(root).Unlock("admin", "pw-1", T0)));
    }

    static Catalog Reopen(string root) => VaultStore.Open(root).Unlock("admin", "pw-1", T0).Catalog;
    static string Blob(string root, PackageEntry p) => Path.Combine(root, "vault", "packages", p.BlobFile);

    [Fact]
    public void AddDriver_adds_hidden_zip_package_and_driver_info()
    {
        var (root, a) = NewVault();
        var d = a.AddDriver(DriverFixture.Printer(_tmp), DriverFixture.MsCat);
        var c = Reopen(root);
        var p = c.Packages.Single(x => x.Id == d.PackageId);
        Assert.True(p.Hidden);
        Assert.Equal(InstallerType.Zip, p.InstallerType);
        Assert.Equal("6.2.1.0", p.Version);
        Assert.Equal("HP LaserJet 1020", p.Name);
        Assert.Equal("hp.inf", p.InstallerFile);
        Assert.True(File.Exists(Blob(root, p)));
        Assert.Equal(d, Assert.Single(c.Drivers!), new DriverComparer());
    }

    [Fact]
    public void Scanner_drivers_get_NAPS2_by_themselves_until_the_admin_picks()
    {
        var root = Path.Combine(_tmp, "Kho Dự án");
        VaultStore.Create(root, "admin", "pw-1");
        var session = VaultStore.Open(root).Unlock("admin", "pw-1", T0);
        var a = new VaultAdmin(session);
        string Scanner(string seed)
        {
            var dir = DriverFixture.Folder(_tmp, new() { ["hp.inf"] = DriverFixture.PrinterInf("Image") }, "hpdrv.dll");
            File.WriteAllText(Path.Combine(dir, "hp.cat"), seed);
            return dir;
        }
        var early = a.AddDriver(Scanner("a"), DriverFixture.MsCat);
        Assert.Null(early.ScanAppId);
        session.Catalog.Packages.Add(session.Catalog.Packages[0] with { Id = "naps2", Name = "NAPS2 (quét tài liệu)" });
        Assert.Null(a.AddDriver(DriverFixture.Printer(_tmp), DriverFixture.MsCat).ScanAppId);
        Assert.Equal("naps2", a.AddDriver(Scanner("b"), DriverFixture.MsCat).ScanAppId);
        string? App() => Reopen(root).Drivers!.Single(d => d.PackageId == early.PackageId).ScanAppId;
        Assert.Equal("naps2", App());                              // NAPS2 came into the vault after this driver
        a.SetScanApp(early.PackageId, null);
        a.UpdateUnits(new() { "UBND" });                           // any later save
        Assert.Null(App());                                        // the admin's own choice stays
    }

    [Theory]
    [InlineData("VID_04F9&PID_0001", "Brother DCP-L2540DW", "bro")]
    [InlineData("VID_04B8&PID_0001", "EPSON DS-530", "eps")]
    [InlineData("VID_04B8&PID_0002", "EPSON Perfection V39", "naps2")]   // ScanSmart does not take it
    [InlineData("VID_04A9&PID_1909", "CanoScan LiDE 110", "naps2")]
    public void A_vendors_scan_app_goes_before_NAPS2_where_it_takes_the_scanner(string usb, string model, string app)
    {
        static PackageEntry App(string id, string name) => new(id, name, "1.0", InstallerType.Exe, "a.exe", "", null, 60, new DetectRule(null, "^A$"), new(), new(), new(), "b.enc", "00", "AA==");
        var d = new Installer.Core.Drivers.DriverInfo("drv-1", model, "Image", null, null, new() { @"USB\" + usb }, new() { model }, "00", "MS");
        var both = new[] { App("naps2", "NAPS2 (quét tài liệu)"), App("bro", "Brother iPrint&Scan"), App("eps", "Epson ScanSmart") };
        string? Linked(Installer.Core.Drivers.DriverInfo x, params PackageEntry[] p) => Installer.Core.Drivers.DriverIds.LinkScanApps(new() { x }, p)!.Single().ScanAppId;
        Assert.Equal(app, Linked(d, both));
        Assert.Equal("naps2", Linked(d, both[0]));                                                  // the vendor's app is not in the vault
        Assert.Equal("mine", Linked(d with { ScanAppId = "mine", ScanAppPicked = true }, both));
    }

    [Fact]
    public void AddDriver_twice_says_exists()
    {
        var (root, a) = NewVault();
        var dir = DriverFixture.Printer(_tmp);
        a.AddDriver(dir, DriverFixture.MsCat);
        Assert.Equal(Strings.DriverExists, Assert.Throws<UserMessageException>(() => a.AddDriver(dir, DriverFixture.MsCat)).Message);
        Assert.Single(Reopen(root).Packages);
        Assert.Single(Directory.GetFiles(Path.Combine(root, "vault", "packages")));
    }

    [Fact]
    public void RemoveDriver_removes_both_and_blob()
    {
        var (root, a) = NewVault();
        var d = a.AddDriver(DriverFixture.Printer(_tmp), DriverFixture.MsCat);
        var blob = Blob(root, Reopen(root).Packages.Single());
        a.RemoveDriver(d.PackageId);
        var c = Reopen(root);
        Assert.Empty(c.Packages);
        Assert.Empty(c.Drivers!);
        Assert.False(File.Exists(blob));
    }

    [Fact]
    public void RemovePackage_of_a_driver_drops_its_DriverInfo()   // the Packager's remove-package drv-…
    {
        var (root, a) = NewVault();
        var d = a.AddDriver(DriverFixture.Printer(_tmp), DriverFixture.MsCat);
        a.RemovePackage(d.PackageId, null);
        var c = Reopen(root);
        Assert.Empty(c.Packages);
        Assert.Empty(c.Drivers!);
    }

    [Fact]
    public void AddPackage_refuses_drv_prefix()
    {
        var (_, a) = NewVault();
        Assert.Throws<UserMessageException>(() => a.AddPackage(SamplePackage.Create(_tmp, id: "drv-0123456789ab")));
    }

    [Fact]
    public void SetScanApp_round_trips()
    {
        var (root, a) = NewVault();
        var d = a.AddDriver(DriverFixture.Printer(_tmp), DriverFixture.MsCat);
        a.SetScanApp(d.PackageId, "hp-scan");
        Assert.Equal("hp-scan", Reopen(root).Drivers!.Single().ScanAppId);
        a.SetScanApp(d.PackageId, null);
        Assert.Null(Reopen(root).Drivers!.Single().ScanAppId);
    }

    // Records holding lists compare the lists by reference.
    sealed class DriverComparer : IEqualityComparer<Installer.Core.Drivers.DriverInfo>
    {
        public bool Equals(Installer.Core.Drivers.DriverInfo? x, Installer.Core.Drivers.DriverInfo? y) =>
            x!.PackageId == y!.PackageId && x.CatSha256 == y.CatSha256 && x.HardwareIds.SequenceEqual(y.HardwareIds) && x.Models.SequenceEqual(y.Models);
        public int GetHashCode(Installer.Core.Drivers.DriverInfo o) => o.PackageId.GetHashCode();
    }

    [Fact]
    public void Drivers_are_never_unpacked_for_an_icon()
    {
        var root = Path.Combine(_tmp, "Kho");
        VaultStore.Create(root, "admin", "pw-1");
        var a = new VaultAdmin(VaultStore.Open(root).Unlock("admin", "pw-1", T0), _ => new byte[] { 1 });
        a.AddDriver(DriverFixture.Printer(_tmp), DriverFixture.MsCat);
        Assert.Equal(0, a.FillMissingIcons(() => throw new InvalidOperationException("unpacked")));
        var c = Reopen(root);
        Assert.DoesNotContain(c.Packages, p => VaultAdmin.NeedsIcon(c, p));
        Assert.True(VaultAdmin.NeedsIcon(c with { Drivers = null }, c.Packages.Single()));   // only being a driver keeps it out
    }
}
