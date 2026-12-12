using System.IO.Compression;
using Installer.Core.Drivers;
using Installer.Core.Errors;
using static Installer.Core.Tests.Drivers.DriverFixture;

namespace Installer.Core.Tests.Drivers;

public class DriverCheckTests : IDisposable
{
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "SI_drv_" + Guid.NewGuid().ToString("N"));

    public DriverCheckTests() => Directory.CreateDirectory(_tmp);
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }

    static string Refused(string folder, Func<string, CatSignature>? cat = null) =>
        Assert.Throws<UserMessageException>(() => DriverCheck.Check(folder, cat ?? MsCat)).Message;

    [Fact]
    public void Accepts_printer_inf_with_microsoft_cat()
    {
        var dir = Printer(_tmp);
        var d = DriverCheck.Check(dir, MsCat);
        var sha = Sha(Path.Combine(dir, "hp.cat"));
        Assert.Equal("drv-" + sha[..12], d.PackageId);
        Assert.Equal(sha, d.CatSha256);
        Assert.Equal("Printer", d.Class);
        Assert.Equal("HP LaserJet 1020", d.Name);
        Assert.Equal(new[] { "HP LaserJet 1020" }, d.Models);
        Assert.Equal(new[] { @"USB\VID_03F0&PID_2B17", "HPLASERJET1020" }, d.HardwareIds);
        Assert.Equal("HP", d.Provider);
        Assert.Equal("05/01/2024,6.2.1.0", d.DriverVer);
        Assert.Equal(Ms.Signer, d.Signer);
    }

    [Fact]
    public void Refuses_vendor_signed_cat() =>
        Assert.Equal(Strings.DriverNotMicrosoft, Refused(Printer(_tmp), _ => new CatSignature(true, "CN=HP Inc.", false)));

    [Fact]
    public void Refuses_missing_source_file()
    {
        var dir = Folder(_tmp, new() { ["hp.inf"] = PrinterInf() }, "hp.cat");
        Assert.Equal(string.Format(Strings.DriverMissingFile, "hpdrv.dll"), Refused(dir));
    }

    /// <summary>Modelled on Canon's LiDE 110 package: the amd64 sections name a file that sits inside a cabinet of the folder.</summary>
    const string Lide = """
        [Version]
        Signature="$CHICAGO$"
        Class=Image
        Provider=%Mfg%
        CatalogFile.NTamd64=CNQ9601.cat
        DriverVer=03/10/2016,20.4.2.18

        [Manufacturer]
        %Mfg%=Models,NTamd64

        [Models.NTamd64]
        "CanoScan LiDE 110"=Inst,USB\VID_04A9&PID_1909

        [SourceDisksNames]
        1="Canon CD-ROM",OLD.CAB
        [SourceDisksNames.amd64]
        1=%Disk%
        86=%Disk%,SCN01.CAB

        [SourceDisksFiles]
        ONLYX86.DLL=1
        [SourceDisksFiles.amd64]
        CNQ9601N.DLL=1
        CNSR0B.ICC=86

        [Strings]
        Mfg="Canon"
        Disk="Canon Installation Disk"
        """;

    string LideFolder(params string[] files)
    {
        var dir = Folder(_tmp, new() { ["CNQ9601.inf"] = Lide }, files.Append("CNQ9601.cat").ToArray());
        File.WriteAllText(Path.Combine(dir, "SCN01.CAB"), "MSCF and the files");
        return dir;
    }

    [Fact]
    public void File_inside_the_named_cab_counts_as_present()
    {
        Assert.Equal("CanoScan LiDE 110", DriverCheck.Check(LideFolder("CNQ9601N.DLL"), MsCat).Name);   // ONLYX86.DLL is not asked for
        Assert.Equal("CanoScan LiDE 110", DriverCheck.Check(LideFolder("CNQ9601N.DL_"), MsCat).Name);   // compressed name
    }

    [Fact]
    public void File_that_is_nowhere_is_still_refused()
    {
        Assert.Equal(string.Format(Strings.DriverMissingFile, "CNQ9601N.DLL"), Refused(LideFolder()));   // its disk names no cab
        var noCab = LideFolder("CNQ9601N.DLL");
        File.Delete(Path.Combine(noCab, "SCN01.CAB"));
        Assert.Equal(string.Format(Strings.DriverMissingFile, "CNSR0B.ICC"), Refused(noCab));
        var tagOnly = LideFolder("CNQ9601N.DLL");
        File.WriteAllText(Path.Combine(tagOnly, "SCN01.CAB"), "only a disk tag, no cabinet");
        Assert.Equal(string.Format(Strings.DriverMissingFile, "CNSR0B.ICC"), Refused(tagOnly));
    }

    [Fact]
    public void Refuses_folder_without_printer_or_image_inf() =>
        Assert.Equal(Strings.DriverNoDeviceInf, Refused(Folder(_tmp, new() { ["usb.inf"] = PrinterInf(cls: "USB") }, "hp.cat", "hpdrv.dll")));

    [Fact]
    public void Refuses_inf_without_amd64() =>
        Assert.Equal(Strings.DriverNoX64, Refused(Folder(_tmp, new() { ["hp.inf"] = PrinterInf(deco: "NTx86") }, "hp.cat", "hpdrv.dll")));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Refuses_cat_outside_folder(bool absolute)
    {
        // A genuine-looking .cat outside the folder plus an unsigned decoy of the same name inside it.
        var outside = Path.Combine(_tmp, "ngoai", "hp.cat");
        Directory.CreateDirectory(Path.GetDirectoryName(outside)!);
        File.WriteAllText(outside, "signed");
        var catRef = absolute ? outside : @"..\..\ngoai\hp.cat";
        var dir = Folder(_tmp, new() { ["hp.inf"] = PrinterInf(cat: catRef) }, "hp.cat", "hpdrv.dll");
        var seen = new List<string>();
        Assert.Equal(string.Format(Strings.DriverMissingFile, catRef), Refused(dir, p => { seen.Add(p); return Ms; }));
        Assert.Empty(seen);   // never read the outside file
    }

    [Fact]
    public void Companion_dot4_inf_rides_along()
    {
        var dot4 = PrinterInf(cls: "Dot4", cat: "dot4.cat", file: "dot4.sys").Replace(@"USB\VID_03F0&PID_2B17", @"dot4\vid_03f0&pid_2b17&dot4");
        var dir = Folder(_tmp, new() { ["a-dot4.inf"] = dot4, ["hp.inf"] = PrinterInf() }, "hp.cat", "hpdrv.dll", "dot4.cat", "dot4.sys");
        var d = DriverCheck.Check(dir, MsCat);
        Assert.Equal("Printer", d.Class);
        Assert.Equal("drv-" + Sha(Path.Combine(dir, "hp.cat"))[..12], d.PackageId);   // the printer INF's cat, not the companion's
        Assert.Contains(@"DOT4\VID_03F0&PID_2B17&DOT4", d.HardwareIds);
        Assert.Contains(@"USB\VID_03F0&PID_2B17", d.HardwareIds);
    }

    [Fact]
    public void Companion_with_vendor_cat_is_refused()
    {
        var dot4 = PrinterInf(cls: "Dot4", cat: "dot4.cat");
        var dir = Folder(_tmp, new() { ["dot4.inf"] = dot4, ["hp.inf"] = PrinterInf() }, "hp.cat", "hpdrv.dll", "dot4.cat");
        Assert.Equal(Strings.DriverNotMicrosoft, Refused(dir, p => Path.GetFileName(p) == "dot4.cat" ? new CatSignature(true, "CN=HP", false) : Ms));
    }

    [Fact]
    public void DriverSource_refuses_exe()
    {
        var exe = Path.Combine(_tmp, "setup.exe");
        File.WriteAllText(exe, "MZ");
        Assert.Equal(Strings.DriverExeRefused,
            Assert.Throws<UserMessageException>(() => DriverSource.Prepare(exe, Path.Combine(_tmp, "work"))).Message);
    }

    [Fact]
    public void DriverSource_folder_and_inf_and_zip()
    {
        var dir = Printer(_tmp);
        Assert.Equal(dir, DriverSource.Prepare(dir, Path.Combine(_tmp, "w1")));
        Assert.Equal(dir, DriverSource.Prepare(Path.Combine(dir, "hp.inf"), Path.Combine(_tmp, "w2")));
        var zip = Path.Combine(_tmp, "Dự án 1", "driver.zip");
        ZipFile.CreateFromDirectory(dir, zip);
        var work = Path.Combine(_tmp, "w3");
        Assert.Equal(work, DriverSource.Prepare(zip, work));
        Assert.True(File.Exists(Path.Combine(work, "hp.inf")));
    }

    [Fact]
    public void DriverSource_zip_slip_refused()
    {
        var zip = Path.Combine(_tmp, "evil.zip");
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
        using (var w = new StreamWriter(z.CreateEntry("../evil.txt").Open())) w.Write("x");
        var work = Path.Combine(_tmp, "work");
        Assert.Throws<IOException>(() => DriverSource.Prepare(zip, work));
        Assert.False(File.Exists(Path.Combine(_tmp, "evil.txt")));
    }

    [Fact]
    public void ReadCat_on_unsigned_file_is_not_microsoft()
    {
        var cat = Path.Combine(_tmp, "plain.cat");
        File.WriteAllText(cat, "not a catalog");
        var s = DriverCheck.ReadCat(cat);
        Assert.False(s.Valid);
        Assert.False(s.Microsoft);
    }
}
