using System.Diagnostics;
using System.Formats.Asn1;
using System.IO.Compression;
using System.Security.Cryptography;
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

    const string Thumb = "AB12CD34EF56AB12CD34EF56AB12CD34EF56AB12";
    static Func<string, CatSignature> Vendor(string thumb) => p => MsCat(p) with { Signer = "CN=Canon Inc.", Microsoft = false, Thumbprint = thumb };

    [Fact]
    public void Check_accepts_vendor_signed_and_keeps_thumbprint()
    {
        var d = DriverCheck.Check(Printer(_tmp), Vendor(Thumb));
        Assert.Equal(Thumb, d.VendorThumbprint);
        Assert.True(d.VendorSigned);
        Assert.Equal("CN=Canon Inc.", d.Signer);
    }

    [Fact]
    public void Check_still_accepts_whql_with_null_thumbprint()
    {
        var d = DriverCheck.Check(Printer(_tmp), p => MsCat(p) with { Thumbprint = "MS" });
        Assert.Null(d.VendorThumbprint);
        Assert.False(d.VendorSigned);
    }

    [Fact]
    public void Check_refuses_unsigned()
    {
        Assert.Equal(Strings.DriverUnsigned, Refused(Printer(_tmp), p => MsCat(p) with { Valid = false, Microsoft = false, Thumbprint = Thumb }));
        Assert.Equal(Strings.DriverUnsigned, Refused(Printer(_tmp), p => MsCat(p) with { Microsoft = false }));   // signer certificate unreadable
    }

    [Fact]
    public void Check_refuses_two_vendor_signers()
    {
        var dot4 = PrinterInf(cls: "Dot4", cat: "dot4.cat");
        var dir = Folder(_tmp, new() { ["dot4.inf"] = dot4, ["hp.inf"] = PrinterInf() }, "hp.cat", "hpdrv.dll", "dot4.cat");
        Assert.Equal(Strings.DriverTwoSigners, Refused(dir, p => Vendor(Path.GetFileName(p) == "dot4.cat" ? "FF" + Thumb[2..] : Thumb)(p)));
        Assert.Equal(Strings.DriverTwoSigners, Refused(dir, p => Path.GetFileName(p) == "dot4.cat" ? Vendor(Thumb)(p) : MsCat(p)));   // WHQL beside a vendor
    }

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

    [Fact]
    public void An_x86_inf_beside_the_x64_one_is_left_out()   // HP LaserJet Pro M404: hpmoc12a4_x64.inf + hpmoc12a4_x86.inf in one folder
    {
        var dir = Folder(_tmp, new() { ["hp_a86.inf"] = PrinterInf(deco: "NTx86", cat: "x86.cat"), ["hp_x64.inf"] = PrinterInf() }, "hp.cat", "hpdrv.dll");
        Assert.Equal("Printer", DriverCheck.Check(dir, MsCat).Class);
        Assert.Equal(new[] { "hp_x64.inf" }, DriverCheck.X64Infs(dir).Select(i => Path.GetFileName(i.Path)));
    }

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
    public void Inf_changed_after_the_cat_was_signed_is_refused()
    {
        var dot4 = PrinterInf(cls: "Dot4", cat: "hp.cat");
        var dir = Folder(_tmp, new() { ["dot4.inf"] = dot4, ["hp.inf"] = PrinterInf() }, "hp.cat", "hpdrv.dll");
        var signed = MsCat(Path.Combine(dir, "hp.cat"));
        Assert.Equal("Printer", DriverCheck.Check(dir, _ => signed).Class);

        File.AppendAllText(Path.Combine(dir, "dot4.inf"), "\r\n; sửa");   // a companion counts as much as the main INF
        Assert.Equal(string.Format(Strings.DriverInfChanged, "dot4.inf"), Refused(dir, _ => signed));
        Assert.Equal(string.Format(Strings.DriverInfChanged, "dot4.inf"), Refused(dir, _ => Ms));   // no readable signed content
    }

    [Fact]
    public void Cat_covering_the_inf_by_sha1_only_is_accepted()
    {
        var dir = Printer(_tmp);
        var sha1 = SHA1.HashData(File.ReadAllBytes(Path.Combine(dir, "hp.inf")));
        Assert.Equal("Printer", DriverCheck.Check(dir, _ => Ms with { Content = [0x30, 0x16, 0x04, 0x14, .. sha1] }).Class);
    }

    [Fact]
    public void Only_the_signed_content_of_a_cat_is_read()
    {
        byte[] inside = [1, 2, 3, 4, 5], outside = [9, 8, 7, 6, 5];
        var w = new AsnWriter(AsnEncodingRules.DER);
        using (w.PushSequence())
        {
            w.WriteObjectIdentifier("1.2.840.113549.1.7.2");
            using (w.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0)))
            using (w.PushSequence())
            {
                w.WriteInteger(1);
                using (w.PushSetOf()) { }
                using (w.PushSequence())
                {
                    w.WriteObjectIdentifier("1.3.6.1.4.1.311.10.1");
                    using (w.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0)))
                    using (w.PushSequence()) w.WriteOctetString(inside);
                }
                using (w.PushSetOf()) w.WriteOctetString(outside);   // signer infos: where unauthenticated attributes live
            }
        }
        var content = DriverCheck.SignedContent([.. w.Encode(), .. outside]);
        Assert.True(content.AsSpan().IndexOf(inside) >= 0);
        Assert.True(content.AsSpan().IndexOf(outside) < 0);
    }

    [Theory]
    [InlineData("*.dll")]
    [InlineData("hpdrv.d?l")]
    [InlineData("<.dll")]
    public void File_names_are_never_search_patterns(string listed) =>
        Assert.Equal(string.Format(Strings.DriverMissingFile, listed),
            Refused(Folder(_tmp, new() { ["hp.inf"] = PrinterInf(file: listed) }, "hp.cat", "hpdrv.dll")));

    [Theory]
    [InlineData("zip")]
    [InlineData("cab")]
    public void Archive_with_one_top_folder_gives_the_driver_folder(string kind)
    {
        var inner = Path.Combine(_tmp, "src", "LBP2900", "x64");
        Directory.CreateDirectory(Path.GetDirectoryName(inner)!);
        Directory.Move(Printer(_tmp), inner);
        Directory.CreateDirectory(Path.Combine(_tmp, "src", "LBP2900", "doc"));
        File.WriteAllText(Path.Combine(_tmp, "src", "LBP2900", "doc", "usb.inf"), PrinterInf(cls: "USB"));   // not a printer/scanner INF
        var file = Path.Combine(_tmp, "driver." + kind);
        if (kind == "zip") ZipFile.CreateFromDirectory(Path.Combine(_tmp, "src"), file);
        else MakeCab(Path.Combine(_tmp, "src"), file);

        var dir = DriverSource.Prepare(file, Path.Combine(_tmp, "work"));

        Assert.Equal(Path.Combine(_tmp, "work", "LBP2900", "x64"), dir);
        Assert.Equal("HP LaserJet 1020", DriverCheck.Check(dir, MsCat).Name);
    }

    /// <summary>Windows' own makecab.exe, keeping the folders.</summary>
    static void MakeCab(string from, string cab)
    {
        var ddf = cab + ".ddf";
        File.WriteAllText(ddf, $"""
            .Set CabinetNameTemplate={Path.GetFileName(cab)}
            .Set DiskDirectoryTemplate="{Path.GetDirectoryName(cab)}"
            .Set MaxDiskSize=0
            .Set RptFileName=nul
            .Set InfFileName=nul

            """ + string.Concat(Directory.GetFiles(from, "*", SearchOption.AllDirectories).Select(f => $"\"{f}\" \"{Path.GetRelativePath(from, f)}\"\r\n")));
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "makecab.exe"), ["/F", ddf]) { CreateNoWindow = true, RedirectStandardOutput = true })!;
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.True(File.Exists(cab));
    }

    [Fact]
    public void Archive_with_several_driver_folders_stays_refused()
    {
        foreach (var arch in new[] { "x64", "x86" })
        {
            Directory.CreateDirectory(Path.Combine(_tmp, "src"));
            Directory.Move(Printer(_tmp), Path.Combine(_tmp, "src", arch));
        }
        var zip = Path.Combine(_tmp, "driver.zip");
        ZipFile.CreateFromDirectory(Path.Combine(_tmp, "src"), zip);
        Assert.Equal(Strings.DriverNoDeviceInf, Refused(DriverSource.Prepare(zip, Path.Combine(_tmp, "work"))));
    }

    [Fact]
    public void Cat_beside_the_descended_folder_is_refused()
    {
        var dir = Folder(_tmp, new() { ["hp.inf"] = PrinterInf(cat: @"..\hp.cat") }, "hpdrv.dll");
        var src = Path.Combine(_tmp, "src");
        Directory.CreateDirectory(src);
        Directory.Move(dir, Path.Combine(src, "x64"));
        File.WriteAllText(Path.Combine(src, "hp.cat"), "signed");
        var zip = Path.Combine(_tmp, "driver.zip");
        ZipFile.CreateFromDirectory(src, zip);
        Assert.Equal(string.Format(Strings.DriverMissingFile, @"..\hp.cat"), Refused(DriverSource.Prepare(zip, Path.Combine(_tmp, "work"))));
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

    [Theory]
    [InlineData("Image", true)]
    [InlineData("USB", false)]
    public void A_package_with_a_printer_and_a_scanner_part_is_marked(string cls, bool multi)
    {
        var part = PrinterInf(cls: cls, cat: "scan.cat", file: "scan.sys");
        var dir = Folder(_tmp, new() { ["a-scan.inf"] = part, ["hp.inf"] = PrinterInf() }, "hp.cat", "hpdrv.dll", "scan.cat", "scan.sys");
        Assert.Equal(multi, DriverCheck.Check(dir, MsCat).Multi);
    }
}
