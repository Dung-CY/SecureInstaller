using System.Security.Cryptography;
using Installer.Core.Crypto;
using Installer.Core.Vault;

namespace Installer.Core.Server;

/// <summary>The catalog signing key wrapped with the server Admin's password, as VaultStore wraps it for a portable admin.</summary>
public static class AdminKey
{
    public static (string WrappedB64, string SaltB64) Wrap(byte[] signingKey, string password)
    {
        var salt = KeyDerivation.NewSalt();
        return (Convert.ToBase64String(KeyWrap.Wrap(signingKey, KeyDerivation.DeriveKek(password, salt))), Convert.ToBase64String(salt));
    }

    /// <summary>null for a wrong password, bad input, or a key that does not match <paramref name="signingPublicSpki"/>.</summary>
    public static byte[]? Unwrap(string? wrappedB64, string? saltB64, string password, byte[] signingPublicSpki)
    {
        if (wrappedB64 is null || saltB64 is null) return null;
        try
        {
            var key = KeyWrap.Unwrap(Convert.FromBase64String(wrappedB64), KeyDerivation.DeriveKek(password, Convert.FromBase64String(saltB64)));
            using var ec = ECDsa.Create();
            ec.ImportPkcs8PrivateKey(key, out _);
            return CryptographicOperations.FixedTimeEquals(ec.ExportSubjectPublicKeyInfo(), signingPublicSpki) ? key : null;
        }
        catch (Exception e) when (e is BadCredentialsException or CryptographicException or FormatException or ArgumentException) { return null; }
    }
}
