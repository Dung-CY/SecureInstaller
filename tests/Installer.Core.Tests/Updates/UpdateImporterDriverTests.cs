using System.IO.Compression;
using System.Reflection;
using Installer.Core.Drivers;
using Installer.Core.Install;
using Installer.Core.Tests.Drivers;
using Installer.Core.Updates;
using Installer.Core.Vault;

namespace Installer.Core.Tests.Updates;

/// <summary>Forwards every call to a folder backend except AddDriver, which checks .cat files with a fake signature.</summary>
public class CatBackend : DispatchProxy
{
    public IAdminBackend Inner = null!;
    public VaultAdmin Admin = null!;
    public Func<string, CatSignature> Cat = DriverFixture.MsCat;
    public List<string> Added = new();

    protected override object? Invoke(MethodInfo? m, object?[]? args)
    {
        if (m!.Name == nameof(IAdminBackend.AddDriver)) { Added.Add((string)args![0]!); return Admin.AddDriver((string)args[0]!, Cat); }
        try { return m.Invoke(Inner, args); }
        catch (TargetInvocationException e) { throw e.InnerException!; }
    }
}

public class UpdateImporterDriverTests : IDisposable
{
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "SI_impdrv_" + Guid.NewGuid().ToString("N"), "Dự án 1");
    static readonly DateTimeOffset T0 = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);

    public UpdateImporterDriverTests() => Directory.CreateDirectory(_tmp);
    public void Dispose() { try { Directory.Delete(Path.GetDirectoryName(_tmp)!, true); } catch { } }

    (IAdminBackend Backend, CatBackend Proxy) NewVault()
    {
        var root = Path.Combine(_tmp, "Kho");
        VaultStore.Create(root, "admin", "pw-1");
        var s = VaultStore.Open(root).Unlock("admin", "pw-1", T0);
        var b = DispatchProxy.Create<IAdminBackend, CatBackend>();
        var p = (CatBackend)(object)b;
        p.Inner = new FolderAdminBackend(s, null, Path.Combine(root, "logs"), Path.Combine(_tmp, "fb"));
        p.Admin = new VaultAdmin(s);
        return (b, p);
    }

    UpdateImporter Importer(IAdminBackend a) => new(a, () => TempWorkspace.Create(Path.Combine(_tmp, "ws")));

    /// <summary>An update zip holding the fixture printer driver folder, zipped as the Cập nhật app does.</summary>
    string DriverZip(params (UpdateItem, string)[] more)
    {
        var folder = DriverFixture.Printer(_tmp);
        var zip = Path.Combine(_tmp, "drv-" + Guid.NewGuid().ToString("N")[..6] + ".zip");
        ZipFile.CreateFromDirectory(folder, zip);
        var item = new UpdateItem("driver:USB\\VID_03F0&PID_2B17", "driver:USB\\VID_03F0&PID_2B17", "HP LaserJet 1020", "HP", "6.2.1.0",
            "hp-laserjet-1020.zip", DriverFixture.Sha(zip), DriverFixture.Ms.Signer, false, "Driver", null, null, null);
        return UpdateBundle.Write(Path.Combine(_tmp, "zips"), T0, [(item, zip), .. more]);
    }

    static IReadOnlyDictionary<string, string?> NoAsk(IReadOnlyList<Unmapped> u) => throw new Xunit.Sdk.XunitException("map must not be called");

    [Fact]
    public async Task Driver_item_added_without_mapping()
    {
        var (a, p) = NewVault();
        var r = await Importer(a).ImportZipAsync(DriverZip(), NoAsk, default);
        Assert.Empty(r.Skipped);
        var d = Assert.Single(a.Catalog.Drivers!);
        Assert.Equal("HP LaserJet 1020", d.Name);
        Assert.Contains(a.Catalog.Packages, x => x.Id == d.PackageId && x.Hidden);
        Assert.Contains(r.Notes, n => n.Contains("HP LaserJet 1020"));
        Assert.Single(p.Added);
    }

    [Fact]
    public async Task Cancelling_the_pairing_dialog_adds_no_driver()
    {
        var (a, p) = NewVault();
        var cmd = Path.Combine(_tmp, "cai.cmd");
        File.WriteAllText(cmd, "echo 1");
        var soft = new UpdateItem("k1", "winget:Vendor.App", "Vendor App", "Vendor", "1.0", "cai.cmd", DriverFixture.Sha(cmd), null, true, "script", null, null, null);
        var zip = DriverZip((soft, cmd));
        await Assert.ThrowsAsync<OperationCanceledException>(() => Importer(a).ImportZipAsync(zip, _ => throw new OperationCanceledException(), default));
        Assert.Empty(p.Added);
        Assert.Empty(a.Catalog.Packages);

        IReadOnlyList<Unmapped>? asked = null;   // answered: the dialog shows the program only, and the driver is added
        await Importer(a).ImportZipAsync(zip, u => { asked = u; return new Dictionary<string, string?>(); }, default);
        Assert.Equal("k1", Assert.Single(asked!).Item.Key);
        Assert.Single(a.Catalog.Drivers!);
    }

    [Fact]
    public async Task Existing_driver_is_note()
    {
        var (a, _) = NewVault();
        var zip = DriverZip();
        await Importer(a).ImportZipAsync(zip, NoAsk, default);
        var r = await Importer(a).ImportZipAsync(zip, NoAsk, default);
        Assert.Empty(r.Skipped);
        Assert.Contains(r.Notes, n => n.Contains(Strings.DriverExists));
        Assert.Single(a.Catalog.Drivers!);
    }

    [Fact]
    public async Task Vendor_signed_driver_skipped()
    {
        var (a, p) = NewVault();
        p.Cat = _ => new CatSignature(true, "CN=HP Inc.", false);
        var r = await Importer(a).ImportZipAsync(DriverZip(), NoAsk, default);
        Assert.Contains(r.Skipped, s => s.Contains(Strings.DriverNotMicrosoft));
        Assert.Empty(a.Catalog.Drivers ?? new());
        Assert.Empty(a.Catalog.Packages);
    }
}
