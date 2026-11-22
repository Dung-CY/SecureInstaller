using Installer.Core.Model;

namespace Installer.Core.Vault;

public sealed class VaultSession
{
    public string Username { get; }
    public bool IsAdmin { get; }
    /// <summary>Logged in through guest mode: no account, never admin, no session lock.</summary>
    public bool IsGuest { get; }
    public byte[] VaultKey { get; }
    public byte[]? SigningPrivateKey { get; }
    public Catalog Catalog { get; internal set; }
    public VaultStore Store { get; }

    internal VaultSession(string username, bool isAdmin, byte[] vaultKey, byte[]? signingPrivateKey,
        Catalog catalog, VaultStore store, bool isGuest = false)
    {
        Username = username; IsAdmin = isAdmin; IsGuest = isGuest; VaultKey = vaultKey; SigningPrivateKey = signingPrivateKey;
        Catalog = catalog; Store = store;
    }
}
