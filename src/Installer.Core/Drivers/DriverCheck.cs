using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Installer.Core.Errors;
using Installer.Core.Platform;

namespace Installer.Core.Drivers;

/// <summary>Microsoft = validly signed, leaf CN "Microsoft Windows Hardware Compatibility Publisher" and the WHQL EKU.
/// Content = the signed content of the .cat (the list of file hashes), null when it cannot be read.
/// Thumbprint = the leaf's SHA-1 thumbprint (upper hex), null when it cannot be read.</summary>
public record CatSignature(bool Valid, string? Signer, bool Microsoft, byte[]? Content = null, string? Thumbprint = null);

/// <summary>Accepts a driver folder only when it is an x64 printer/scanner driver signed by Microsoft (WHQL) or validly by one maker.
/// Reads files only, never runs one.</summary>
public static class DriverCheck
{
    const string WhqlCn = "Microsoft Windows Hardware Compatibility Publisher";
    const string WhqlEku = "1.3.6.1.4.1.311.10.3.5";

    /// <summary>Never throws: an unreadable or unsigned file is not valid.</summary>
    public static CatSignature ReadCat(string catPath)
    {
        var sig = Authenticode.Read(catPath);
        if (sig is null) return new CatSignature(false, null, false);
        var ms = false;
        string? thumb = null;
        try
        {
            // The PKCS#7 signer's certificate (same leaf SignedCms would give), read from the file bytes.
            using var raw = X509Certificate.CreateFromSignedFile(catPath);
            using var leaf = new X509Certificate2(raw);
            thumb = leaf.Thumbprint;
            ms = leaf.GetNameInfo(X509NameType.SimpleName, false) == WhqlCn
                 && leaf.Extensions.OfType<X509EnhancedKeyUsageExtension>().Any(e => e.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value == WhqlEku));
        }
        catch (CryptographicException) { }
        byte[]? content = null;
        try { content = SignedContent(File.ReadAllBytes(catPath)); }
        catch (Exception ex) when (ex is AsnContentException or IOException or UnauthorizedAccessException) { }
        return new CatSignature(sig.Valid, sig.Name, sig.Valid && ms, content, thumb);
    }

    /// <summary>The content a PKCS#7 SignedData file signs (what SignedCms calls ContentInfo.Content; that class would need a new
    /// package). Nothing after it is returned: signer infos carry attributes the signature does not protect.</summary>
    internal static byte[] SignedContent(byte[] pkcs7)
    {
        var ctx0 = new Asn1Tag(TagClass.ContextSpecific, 0);
        var info = new AsnReader(pkcs7, AsnEncodingRules.BER).ReadSequence();
        info.ReadObjectIdentifier();
        var signed = info.ReadSequence(ctx0).ReadSequence();
        signed.ReadInteger();     // version
        signed.ReadSetOf();       // digest algorithms
        var content = signed.ReadSequence();
        content.ReadObjectIdentifier();
        return content.ReadSequence(ctx0).ReadEncodedValue().ToArray();
    }

    /// <summary>A catalog lists the flat SHA-1 and/or SHA-256 of every .inf it covers.</summary>
    static bool Covers(byte[]? signedContent, byte[] inf) =>
        signedContent.AsSpan().IndexOf(SHA256.HashData(inf)) >= 0 || signedContent.AsSpan().IndexOf(SHA1.HashData(inf)) >= 0;

    /// <summary>In the folder under its own or its compressed name (hpdrv.dl_), or inside the cabinet the INF names for its disk.
    /// SourceDisksNames may place a file in a subfolder: found anywhere under the INF's folder is enough. Names are compared, never used as search patterns.</summary>
    static bool Present(ILookup<string, string> files, string file, string? cab)
    {
        IEnumerable<string> Find(string name) => files[Path.GetFileName(name)];
        return Find(file).Any()
            || Path.GetExtension(file).Length > 1 && Find(file[..^1] + "_").Any()
            || cab is not null && Find(cab).Any(IsCabinet);
    }

    /// <summary>SourceDisksNames may also name a plain disk tag, which holds no files: only a real cabinet counts.</summary>
    static bool IsCabinet(string path)
    {
        Span<byte> head = stackalloc byte[4];
        using var s = File.OpenRead(path);
        return s.ReadAtLeast(head, 4, throwOnEndOfStream: false) == 4 && head.SequenceEqual("MSCF"u8);
    }

    internal static bool IsDeviceClass(string? c) =>
        "Printer".Equals(c, StringComparison.OrdinalIgnoreCase) || "Image".Equals(c, StringComparison.OrdinalIgnoreCase);

    /// <summary>The folder's own INFs that hold a 64-bit part, by name. HP puts an x86-only twin beside each x64 INF: those are no driver for
    /// this PC, so they are neither checked nor stored.</summary>
    internal static List<(string Path, InfFile Inf)> X64Infs(string folder) =>
        Directory.EnumerateFiles(folder, "*.inf").OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .Select(f => (Path: f, Inf: InfFile.Parse(File.ReadAllText(f)))).Where(i => i.Inf.HasAmd64 && i.Inf.Amd64Models.Count > 0).ToList();

    public static DriverInfo Check(string folder, Func<string, CatSignature>? cat = null)
    {
        cat ??= ReadCat;
        var infs = X64Infs(folder);
        if (infs.Count == 0 && Directory.EnumerateFiles(folder, "*.inf").Any()) throw new UserMessageException(Strings.DriverNoX64);
        var main = infs.FirstOrDefault(i => IsDeviceClass(i.Inf.Class));
        if (main.Inf is null) throw new UserMessageException(Strings.DriverNoDeviceInf);

        // Every INF of the folder goes into the package and gets installed, so each one passes every check.
        var signers = new Dictionary<string, CatSignature>();
        var cats = new Dictionary<string, string>();
        var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).ToLookup(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase);
        foreach (var (path, inf) in infs)
        {
            var dir = Path.GetDirectoryName(path)!;
            foreach (var f in inf.SourceFiles)
                if (!Present(files, f, inf.SourceCabs.GetValueOrDefault(f)))
                    throw new UserMessageException(string.Format(Strings.DriverMissingFile, f));
            if (inf.CatalogFileAmd64 is null) throw new UserMessageException(Strings.DriverUnsigned);
            // The signature and the dedupe SHA must be read from the .cat the package stores: only a file inside the INF's folder.
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)) + Path.DirectorySeparatorChar;
            var catPath = Path.GetFullPath(Path.Combine(root, inf.CatalogFileAmd64));
            if (!catPath.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(catPath))
                throw new UserMessageException(string.Format(Strings.DriverMissingFile, inf.CatalogFileAmd64));
            cats[path] = catPath;
            var s = cat(catPath);
            if (!s.Microsoft && (!s.Valid || s.Thumbprint is null)) throw new UserMessageException(Strings.DriverUnsigned);
            if (!Covers(s.Content, File.ReadAllBytes(path))) throw new UserMessageException(string.Format(Strings.DriverInfChanged, Path.GetFileName(path)));
            signers[path] = s;
        }

        // All WHQL, or all one maker's certificate: that one certificate is what an install trusts for its time.
        var vendor = signers.Values.All(s => s.Microsoft) ? null : signers.Values.Select(s => s.Thumbprint).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1
            ? signers.Values.First().Thumbprint!.ToUpperInvariant() : throw new UserMessageException(Strings.DriverTwoSigners);
        var sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(cats[main.Path]))).ToLowerInvariant();
        var models = main.Inf.Amd64Models.Select(m => m.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var ids = infs.SelectMany(i => i.Inf.Amd64Models).SelectMany(m => m.CompatibleIds.Prepend(m.HardwareId))
            .Select(x => x.ToUpperInvariant()).Distinct().ToList();
        var cls = main.Inf.Class!.Equals("Printer", StringComparison.OrdinalIgnoreCase) ? "Printer" : "Image";
        return new DriverInfo(DriverIds.For(sha), models[0], cls, main.Inf.Provider, main.Inf.DriverVer, ids, models, sha,
            signers[main.Path].Signer ?? "",
            Multi: infs.Where(i => IsDeviceClass(i.Inf.Class)).Select(i => i.Inf.Class!.ToUpperInvariant()).Distinct().Count() > 1, VendorThumbprint: vendor);
    }
}
