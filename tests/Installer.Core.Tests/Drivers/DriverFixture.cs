using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Installer.Core.Drivers;

namespace Installer.Core.Tests.Drivers;

/// <summary>Driver folders written to disk for the tests: a printer INF (HP LaserJet 1020, amd64), its .cat and the file it lists.</summary>
static class DriverFixture
{
    public static readonly CatSignature Ms = new(true, "CN=Microsoft Windows Hardware Compatibility Publisher", true);
    /// <summary>A Microsoft .cat covering every .inf beside it as it is now (flat SHA-256, like a real one's signed content).</summary>
    public static CatSignature MsCat(string cat) => Ms with
    {
        Content = Directory.EnumerateFiles(Path.GetDirectoryName(cat)!, "*.inf").SelectMany(f => SHA256.HashData(File.ReadAllBytes(f))).ToArray()
    };

    public static string PrinterInf(string cls = "Printer", string cat = "hp.cat", string deco = "NTamd64", string file = "hpdrv.dll") => $"""
        [Version]
        Signature="$Windows NT$"
        Class={cls}
        Provider=%Mfg%
        CatalogFile={cat}
        DriverVer=05/01/2024,6.2.1.0

        [Manufacturer]
        %Mfg% = HP, {deco}

        [HP.{deco}]
        "HP LaserJet 1020" = Inst, USB\VID_03F0&PID_2B17, HPLaserJet1020
        "HP LaserJet 1020" = Inst, USB\VID_03F0&PID_2B17

        [SourceDisksFiles]
        {file} = 1

        [Strings]
        Mfg="HP"
        """;

    /// <summary>A folder holding <paramref name="infs"/> (file name → text) plus every extra file named, each with some bytes.</summary>
    public static string Folder(string parent, Dictionary<string, string> infs, params string[] files)
    {
        var dir = Path.Combine(parent, "Dự án 1", Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        foreach (var (name, text) in infs) File.WriteAllText(Path.Combine(dir, name), text);
        foreach (var f in files) File.WriteAllText(Path.Combine(dir, f), "bytes of " + f);
        return dir;
    }

    public static string Printer(string parent) =>
        Folder(parent, new() { ["hp.inf"] = PrinterInf() }, "hp.cat", "hpdrv.dll");

    /// <summary>A really signed .cat of this Windows (its leaf is Microsoft's, which matters not: it stands for a maker's) and its signer thumbprint.</summary>
    public static (string Cat, string Thumb) RealCat()
    {
        foreach (var f in Directory.EnumerateFiles(Path.Combine(Environment.SystemDirectory, "CatRoot", "{F750E6C3-38EE-11D1-85E5-00C04FC295EE}"), "*.cat"))
            try
            {
                using var c = new X509Certificate2(X509Certificate.CreateFromSignedFile(f));
                return (f, c.Thumbprint);
            }
            catch (CryptographicException) { }
        throw new InvalidOperationException("no signed .cat in CatRoot");
    }

    public static string Sha(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant();
}
