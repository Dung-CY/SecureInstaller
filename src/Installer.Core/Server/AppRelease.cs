using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Installer.Core.Crypto;
using Installer.Core.Model;
using System.Text.Json;

namespace Installer.Core.Server;

/// <summary>One published SecureInstaller program zip. Signed by the admin key over its <see cref="Json.Options"/> bytes; travels as { json, sigB64 }.</summary>
public sealed record AppRelease(string Version, string Sha256, long Size, DateTimeOffset At)
{
    /// <summary>The upload's request headers: base64 of the manifest JSON, and its signature (the body is the zip).</summary>
    public const string ManifestHeader = "X-Release-Json", SignatureHeader = "X-Release-Sig";

    static readonly Regex VersionShape = new(@"^[0-9]{1,9}(\.[0-9]{1,9}){0,3}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Digits and dots, at most 4 parts: safe to use as a file name and to compare with VersionComparer.</summary>
    public static bool IsValidVersion(string? v) => v is { Length: <= 40 } && VersionShape.IsMatch(v);

    public bool IsWellFormed => IsValidVersion(Version) && Sha256 is { Length: 64 } && Sha256.All(Uri.IsHexDigit) && Size > 0;

    public static (string Json, string SigB64) Sign(AppRelease r, byte[] signingPrivatePkcs8)
    {
        var json = JsonSerializer.Serialize(r, Json.Options);
        return (json, Convert.ToBase64String(CatalogSigner.Sign(Encoding.UTF8.GetBytes(json), signingPrivatePkcs8)));
    }

    /// <summary>The release when the signature verifies and the fields are sane; null for anything else (never throws on bad input).</summary>
    public static AppRelease? Open(string json, string sigB64, byte[] signingPublicSpki)
    {
        try
        {
            if (!CatalogSigner.Verify(Encoding.UTF8.GetBytes(json), Convert.FromBase64String(sigB64), signingPublicSpki)) return null;
            var r = JsonSerializer.Deserialize<AppRelease>(json, Json.Options);
            return r is { IsWellFormed: true } ? r : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or CryptographicException or ArgumentException) { return null; }
    }
}
