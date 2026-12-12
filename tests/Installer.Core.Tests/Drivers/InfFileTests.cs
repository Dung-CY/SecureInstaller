using Installer.Core.Drivers;

namespace Installer.Core.Tests.Drivers;

public class InfFileTests
{
    const string Canon = """
        [Version]
        Signature="$Windows NT$"
        Class=Printer
        Provider=%Mfg%
        DriverVer=07/12/2013,3.30.0.0
        CatalogFile=wrong.cat
        CatalogFile.NTamd64=cnab4std.cat

        [Manufacturer]
        %Mfg% = Canon, NTamd64.10.0...16299, NTx86

        [Canon.NTamd64.10.0...16299]
        %LBP% = Inst, USBPRINT\CanonLBP2900287A, LBP2900

        [Canon.NTx86]
        "X86only" = I, USB\VID_04A9&PID_FFFF

        [SourceDisksFiles]
        cnab4std.dll = 1
        [SourceDisksFiles.amd64]
        cnab4x64.dll = 1

        [Strings]
        Mfg="Canon"
        LBP="Canon LBP2900"
        [Strings.0411]
        LBP="ジャパン"
        """;

    [Fact] public void Parses_amd64_models_with_strings_and_decorations()
    {   var inf = InfFile.Parse(Canon);
        Assert.Equal("Printer", inf.Class);
        Assert.Equal("Canon", inf.Provider);
        Assert.Equal("07/12/2013,3.30.0.0", inf.DriverVer);
        Assert.True(inf.HasAmd64);
        Assert.Equal("cnab4std.cat", inf.CatalogFileAmd64);
        var m = Assert.Single(inf.Amd64Models);
        Assert.Equal("Canon LBP2900", m.Name);
        Assert.Equal(@"USBPRINT\CanonLBP2900287A", m.HardwareId);
        Assert.Equal(new[] { "LBP2900" }, m.CompatibleIds);
        Assert.DoesNotContain(inf.Amd64Models, x => x.HardwareId.Contains("VID_04A9&PID_FFFF") || x.CompatibleIds.Any(c => c.Contains("PID_FFFF")));
        Assert.Equal(new[] { "cnab4x64.dll" }, inf.SourceFiles); }   // the amd64 section replaces the plain one

    [Fact] public void No_amd64_section_means_HasAmd64_false()
    {   var inf = InfFile.Parse("[Version]\nClass=Image\nCatalogFile=a.cat\n[Manufacturer]\nX=X, NTx86\n[X.NTx86]\nA=I, USB\\VID_1&PID_2\n");
        Assert.False(inf.HasAmd64);
        Assert.Empty(inf.Amd64Models);
        Assert.Equal("a.cat", inf.CatalogFileAmd64); }

    [Fact] public void Comments_quotes_and_continuations()
    {   var inf = InfFile.Parse("""
            [Version] ; header
            Class = "Ima;ge" ; not part
            [Manufacturer]
            "HP; Inc" = HP, ntAMD64
            [HP.NTamd64]
            "Scan ""Jet"", 200" = Inst, \
               USB\VID_03F0&PID_1, \
               USB\Class_FF
            """);
        Assert.Equal("Ima;ge", inf.Class);
        var m = Assert.Single(inf.Amd64Models);
        Assert.Equal("Scan \"Jet\", 200", m.Name);
        Assert.Equal(@"USB\VID_03F0&PID_1", m.HardwareId);
        Assert.Equal(new[] { @"USB\Class_FF" }, m.CompatibleIds); }

    [Fact] public void SplitDriverVer_reads_date_and_version()
    {   var (d, v) = InfFile.SplitDriverVer("07/12/2013,3.30.0.0");
        Assert.Equal(new DateTime(2013, 7, 12), d);
        Assert.Equal(new Version(3, 30, 0, 0), v);
        Assert.Equal((null, null), InfFile.SplitDriverVer(null));
        Assert.Equal((null, null), InfFile.SplitDriverVer("junk")); }

    [Fact] public void Garbage_text_does_not_throw()
    {   foreach (var t in new[] { "", "\0\0", "[", "[Manufacturer]\n=\n,,,\n%%%\n[.NTamd64]\n=,\n", "x=\"unterminated\\", "[Strings]\na=%b%\nb=%a%\n[Version]\nClass=%a%" })
            InfFile.Parse(t); }
}
