using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Installer.Core.Errors;
using Installer.Core.Platform;

namespace Installer.Core.Drivers;

/// <summary>Microsoft = validly signed, leaf CN "Microsoft Windows Hardware Compatibility Publisher" and the WHQL EKU.</summary>
public record CatSignature(bool Valid, string? Signer, bool Microsoft);

/// <summary>Accepts a driver folder only when it is a WHQL printer/scanner driver for x64. Reads files only, never runs one.</summary>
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
        try
        {
            // The PKCS#7 signer's certificate (same leaf SignedCms would give), read from the file bytes.
            using var raw = X509Certificate.CreateFromSignedFile(catPath);
            using var leaf = new X509Certificate2(raw);
            ms = leaf.GetNameInfo(X509NameType.SimpleName, false) == WhqlCn
                 && leaf.Extensions.OfType<X509EnhancedKeyUsageExtension>().Any(e => e.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value == WhqlEku));
        }
        catch (CryptographicException) { }
        return new CatSignature(sig.Valid, sig.Name, sig.Valid && ms);
    }

    /// <summary>In the folder under its own or its compressed name (hpdrv.dl_), or inside the cabinet the INF names for its disk.
    /// SourceDisksNames may place a file in a subfolder: found anywhere under the INF's folder is enough.</summary>
    static bool Present(string dir, string file, string? cab)
    {
        IEnumerable<string> Find(string name) => Directory.EnumerateFiles(dir, Path.GetFileName(name), SearchOption.AllDirectories);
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

    public static DriverInfo Check(string folder, Func<string, CatSignature>? cat = null)
    {
        cat ??= ReadCat;
        var infs = Directory.EnumerateFiles(folder, "*.inf").OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .Select(f => (Path: f, Inf: InfFile.Parse(File.ReadAllText(f)))).ToList();
        var main = infs.FirstOrDefault(i => i.Inf.Class is { } c && (c.Equals("Printer", StringComparison.OrdinalIgnoreCase) || c.Equals("Image", StringComparison.OrdinalIgnoreCase)));
        if (main.Inf is null) throw new UserMessageException(Strings.DriverNoDeviceInf);

        // Every INF of the folder goes into the package and gets installed, so each one passes every check.
        var signers = new Dictionary<string, CatSignature>();
        var cats = new Dictionary<string, string>();
        foreach (var (path, inf) in infs)
        {
            if (!inf.HasAmd64 || inf.Amd64Models.Count == 0) throw new UserMessageException(Strings.DriverNoX64);
            var dir = Path.GetDirectoryName(path)!;
            foreach (var f in inf.SourceFiles)
                if (!Present(dir, f, inf.SourceCabs.GetValueOrDefault(f)))
                    throw new UserMessageException(string.Format(Strings.DriverMissingFile, f));
            if (inf.CatalogFileAmd64 is null) throw new UserMessageException(Strings.DriverNotMicrosoft);
            // The signature and the dedupe SHA must be read from the .cat the package stores: only a file inside the INF's folder.
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)) + Path.DirectorySeparatorChar;
            var catPath = Path.GetFullPath(Path.Combine(root, inf.CatalogFileAmd64));
            if (!catPath.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(catPath))
                throw new UserMessageException(string.Format(Strings.DriverMissingFile, inf.CatalogFileAmd64));
            cats[path] = catPath;
            var s = cat(catPath);
            if (!s.Microsoft) throw new UserMessageException(Strings.DriverNotMicrosoft);
            signers[path] = s;
        }

        var sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(cats[main.Path]))).ToLowerInvariant();
        var models = main.Inf.Amd64Models.Select(m => m.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var ids = infs.SelectMany(i => i.Inf.Amd64Models).SelectMany(m => m.CompatibleIds.Prepend(m.HardwareId))
            .Select(x => x.ToUpperInvariant()).Distinct().ToList();
        var cls = main.Inf.Class!.Equals("Printer", StringComparison.OrdinalIgnoreCase) ? "Printer" : "Image";
        return new DriverInfo(DriverIds.For(sha), models[0], cls, main.Inf.Provider, main.Inf.DriverVer, ids, models, sha,
            signers[main.Path].Signer ?? "");
    }
}
