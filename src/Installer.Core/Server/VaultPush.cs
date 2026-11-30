using System.Security.Cryptography;
using Installer.Core.Model;
using Installer.Core.Vault;

namespace Installer.Core.Server;

public sealed record MigratedAccount(string User, AccountRole Role, string TempPassword);

public sealed record PushReport(int Packages, int Blobs, int Docs, int DataFiles, IReadOnlyList<MigratedAccount> Accounts);

/// <summary>Copies a portable vault into an empty server. Reads the old vault only, never writes to it.</summary>
public static class VaultPush
{
    public const string ServerNotEmpty = Strings.ServerNotEmpty;

    // No 0/O/o, 1/l/I/i: the password is read off a sheet and typed by hand.
    const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghjkmnpqrstuvwxyz23456789";

    public static string NewTempPassword() => RandomNumberGenerator.GetString(Alphabet, 10);

    /// <param name="saveAccounts">Called with every account and its temporary password before anything is uploaded, so a
    /// failed save stops the push and no account can exist whose password nobody knows.</param>
    /// <param name="serverAdminPassword">The server Admin's password: the vault signing key is uploaded wrapped with it, so that
    /// Admin can sign Dữ liệu tổng after logging in. The server has exactly one Admin, so every other old admin arrives as Centre.</param>
    public static async Task<PushReport> RunAsync(VaultSession old, ServerClient admin, IProgress<string>? progress, CancellationToken ct,
        Action<IReadOnlyList<MigratedAccount>>? saveAccounts = null, string? serverAdminPassword = null)
    {
        if (old.SigningPrivateKey is null) throw new NotAdminException("Chỉ quản trị viên mới được thực hiện thao tác này");
        if (serverAdminPassword is null || admin.User is null) throw new InvalidOperationException(Strings.PushNeedsAdmin);
        if ((await admin.GetAdminStateAsync(ct).ConfigureAwait(false)).HasCatalog) throw new InvalidOperationException(ServerNotEmpty);

        var root = old.Store.Root;
        var cat = old.Catalog;
        int blobs = 0, docs = 0, data = 0;
        var accounts = old.Store.Meta.Users.Where(u => !string.Equals(u.Username, old.Username, StringComparison.OrdinalIgnoreCase))
            .Select(u => new MigratedAccount(u.Username, AccountRole.Centre, NewTempPassword())).ToList();
        // Checked before anything leaves this machine: the server would refuse to turn its own Admin into Centre mid-push.
        if (accounts.Any(a => string.Equals(a.User, admin.User, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(string.Format(Strings.PushNameClash, admin.User));
        saveAccounts?.Invoke(accounts);

        // The catalog goes last: it is the "server not empty" marker, so a failure at any earlier step leaves a server that can be
        // pushed again (the key and the accounts are upserts, the blobs are overwritten).
        var (w, salt) = AdminKey.Wrap(old.SigningPrivateKey, serverAdminPassword);
        await admin.PutSigningKeyAsync(admin.User, w, salt, ct).ConfigureAwait(false);
        foreach (var a in accounts)
        {
            progress?.Report($"Đang tạo tài khoản {a.User}…");
            await admin.PushAccountAsync(new AccountPush(a.User, a.Role, null, a.TempPassword, true), ct).ConfigureAwait(false);
        }

        foreach (var e in cat.Packages)
        {
            progress?.Report($"Đang tải lên {e.Id} {e.Version}…");
            await using (var f = File.OpenRead(Path.Combine(root, "vault", "packages", e.BlobFile)))
                await admin.UploadBlobAsync(e.BlobFile, e.Sha256.ToLowerInvariant(), f, ct).ConfigureAwait(false);
            blobs++;
            foreach (var name in e.Docs)
            {
                var file = PackageBuilder.DocFileFor(e, root, name);
                if (!File.Exists(file)) continue;
                await using var f = File.OpenRead(file);
                await admin.UploadDocAsync(e.Id, e.Version, name, f, ct).ConfigureAwait(false);
                docs++;
            }
        }

        foreach (var id in cat.Packages.Select(p => p.Id).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var dir = Path.Combine(root, "DuLieu", id);
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                await using var f = File.OpenRead(file);
                await admin.UploadDataFileAsync(id, Path.GetRelativePath(dir, file), f, ct).ConfigureAwait(false);
                data++;
            }
        }

        var header = CatalogHeader.Build(cat, old.Store.Meta.VaultId);
        var (json, sig) = CatalogHeader.Sign(header, old.SigningPrivateKey);
        await admin.PushCatalogAsync(new CatalogPush(json, sig, old.Store.Meta.SigningPublicKeyB64, cat), ct).ConfigureAwait(false);

        return new PushReport(cat.Packages.Count, blobs, docs, data, accounts);
    }
}
