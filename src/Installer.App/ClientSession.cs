using Installer.Core.Model;
using Installer.Core.Repository;
using Installer.Core.Scanning;
using Installer.Core.Server;
using Installer.Core.Vault;

namespace Installer.App;

/// <summary>The logged-in session in either mode. <paramref name="Vault"/> is non-null only in folder-vault mode
/// (the admin, machine and repair screens read it); a server session has its catalog and keys from the server.</summary>
public sealed record ClientSession(string Username, AccountRole Role, string? Unit, bool MustChangePassword, Catalog Catalog,
    Guid VaultId, IRepositorySource Repo, VaultSession? Vault)
{
    // folder mode: the admin edits the vault's catalog in place, so the live one is read from the vault
    public Catalog Catalog { get => Vault?.Catalog ?? _catalog; init => _catalog = value; }
    private readonly Catalog _catalog = Catalog;

    /// <summary>Dữ liệu tổng, the queues, Sổ sửa chữa and the sổ máy quét (folder files or the server API); null when the session has none.</summary>
    public IMachineData? Data { get; init; }

    /// <summary>Quản trị over the server, made only when the login unwrapped the signing key (admin = holds the key, as in folder mode).</summary>
    public IAdminBackend? Admin { get; init; }

    public bool IsAdmin => Vault?.IsAdmin ?? Admin != null;
    public bool IsGuest => Role == AccountRole.Guest;

    /// <summary>A unit account works only for its own unit: the setup screen shows it read-only.</summary>
    public string? LockedUnit => Role == AccountRole.Unit ? Unit : null;

    public static ClientSession FromVault(VaultSession v, IRepositorySource repo) =>
        new(v.Username, v.IsGuest ? AccountRole.Guest : v.IsAdmin ? AccountRole.Admin : AccountRole.Centre, null, false,
            v.Catalog, v.Store.Meta.VaultId, repo, v);
}
