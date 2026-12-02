using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Installer.Core.Crypto;
using Installer.Core.Model;

namespace Installer.Core.Server;

/// <summary>server.json v2: the config plus a version, signed by the admin key over the exact JSON bytes.</summary>
public sealed record ServerList(ServerConfig Config, int Version)
{
    public static (string Json, string SigB64) Sign(ServerList l, byte[] signingPrivatePkcs8)
    {
        var json = JsonSerializer.Serialize(l, Json.Options);
        return (json, Convert.ToBase64String(CatalogSigner.Sign(Encoding.UTF8.GetBytes(json), signingPrivatePkcs8)));
    }

    /// <summary>Null for a bad signature, bad JSON or a list that fails <see cref="Problem"/>.</summary>
    public static ServerList? Open(string json, string sigB64, byte[] signingPublicSpki)
    {
        try
        {
            if (!CatalogSigner.Verify(Encoding.UTF8.GetBytes(json), Convert.FromBase64String(sigB64), signingPublicSpki)) return null;
            var l = JsonSerializer.Deserialize<ServerList>(json, Json.Options);
            return l?.Config is not null && l.Problem() is null ? l : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or CryptographicException or ArgumentException) { return null; }
    }

    /// <summary>Why this list could lock clients out (null when fine): empty or odd addresses, bad port, no usable pin, no vault or key, version below 1.</summary>
    public string? Problem()
    {
        var c = Config;
        if (Version < 1) return "version";
        // Plain host names or IPv4 only: no port, scheme, path or raw IPv6, which would not form https://host:port/ and could lock clients out.
        if (c.Addresses is not { Count: > 0 } || c.Addresses.Any(a => a is null || a != a.Trim() || a.Length > 253
                || Uri.CheckHostName(a) is not (UriHostNameType.Dns or UriHostNameType.IPv4))
            || c.Addresses.Distinct(StringComparer.OrdinalIgnoreCase).Count() != c.Addresses.Count) return "addresses";
        if (c.Port is < 1 or > 65535) return "port";
        if (!IsPin(c.PinSha256B64)) return "pin";
        if (c.VaultId == Guid.Empty || !IsBase64(c.SigningPublicKeyB64)) return "vault";
        return null;
    }

    static bool IsBase64(string? p)
    {
        try { return p is { Length: > 0 } && Convert.FromBase64String(p).Length > 0; }
        catch (FormatException) { return false; }
    }

    static bool IsPin(string? p)
    {
        try { return p is { Length: > 0 } && Convert.FromBase64String(p).Length == 32; }
        catch (FormatException) { return false; }
    }
}
