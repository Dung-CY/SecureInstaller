using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Installer.Core.Crypto;
using Installer.Core.Drivers;
using Installer.Core.Model;
using Installer.Core.Vault;

namespace Installer.Core.Server;

/// <summary>Everything in a catalog except the packages, plus a hash per package entry (key = "id|version"), signed once.
/// A server sends each role only its visible entries; the client checks each against these hashes.</summary>
public sealed record CatalogHeader(int Version, DateTimeOffset UpdatedAt, Guid VaultId, KeywordScanConfig KeywordScan,
    List<CrackSignature> CrackSignatures, List<Bundle>? Bundles, bool DisableBitLocker, SecureBootPolicy? SecureBoot,
    bool DisableIpv6, List<string>? Units, Dictionary<string, string> EntryHashes,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] List<DriverInfo>? Drivers = null)
{
    public static PackageEntry StripKeys(PackageEntry e) => e with { KeyB64 = "", DocsKeyB64 = null };

    static string Key(PackageEntry e) => $"{e.Id}|{e.Version}";

    public static string EntryHash(PackageEntry e) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(StripKeys(e), Json.Options))).ToLowerInvariant();

    public static CatalogHeader Build(Catalog c, Guid vaultId) =>
        new(c.Version, c.UpdatedAt, vaultId, c.KeywordScan, c.CrackSignatures, c.Bundles, c.DisableBitLocker, c.SecureBoot,
            c.DisableIpv6, c.Units, c.Packages.ToDictionary(Key, EntryHash), c.Drivers);

    public static (string Json, string SigB64) Sign(CatalogHeader h, byte[] signingPrivatePkcs8)
    {
        var json = JsonSerializer.Serialize(h, Json.Options);
        return (json, Convert.ToBase64String(CatalogSigner.Sign(Encoding.UTF8.GetBytes(json), signingPrivatePkcs8)));
    }

    public static CatalogView View(string headerJson, string sigB64, Catalog full, AccountRole role)
    {
        var pkgs = full.Packages.Where(p => PackageVisibility.Visible(p, role, full)).Select(StripKeys).ToList();
        return new CatalogView(headerJson, sigB64, pkgs);
    }

    public static Catalog Open(CatalogView v, byte[] signingPublicSpki)
    {
        CatalogHeader? h;
        try
        {
            if (!CatalogSigner.Verify(Encoding.UTF8.GetBytes(v.HeaderJson), Convert.FromBase64String(v.HeaderSigB64), signingPublicSpki))
                throw new VaultTamperedException(Strings.VaultTampered);
            h = JsonSerializer.Deserialize<CatalogHeader>(v.HeaderJson, Json.Options);
        }
        catch (Exception ex) when (ex is FormatException or JsonException or CryptographicException)
        { throw new VaultTamperedException(Strings.VaultTampered); }
        if (h is null || h.EntryHashes is null || h.KeywordScan is null || h.VaultId == Guid.Empty || v.Packages.Any(p => !h.EntryHashes.TryGetValue(Key(p), out var x) || x != EntryHash(p)))
            throw new VaultTamperedException(Strings.VaultTampered);

        // Bundles: keep only items the view contains (by id), drop bundles left empty.
        var ids = v.Packages.Select(p => p.Id).ToHashSet();
        var bundles = h.Bundles?.Select(b => b with { Items = b.Items.Where(i => ids.Contains(i.PackageId)).ToList() })
            .Where(b => b.Items.Count > 0).ToList();
        return new Catalog(h.Version, h.UpdatedAt, v.Packages, h.KeywordScan, h.CrackSignatures, bundles, 2,
            h.DisableBitLocker, h.SecureBoot, h.DisableIpv6, h.Units, h.Drivers);
    }
}

public sealed record CatalogView(string HeaderJson, string HeaderSigB64, List<PackageEntry> Packages);
