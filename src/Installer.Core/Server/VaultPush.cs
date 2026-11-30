using Installer.Core.Model;
using Installer.Core.Vault;

namespace Installer.Core.Server;

public sealed record PushReport(int Packages, int Blobs, int Docs, int DataFiles, int Accounts);

/// <summary>Copies a portable vault into an empty server. Reads the old vault only, never writes to it.</summary>
public static class VaultPush
{
    public const string ServerNotEmpty = "Máy chủ đã có kho — chỉ nhập vào máy chủ còn trống.";

    public static async Task<PushReport> RunAsync(VaultSession old, ServerClient admin, string tempPassword, IProgress<string>? progress, CancellationToken ct)
    {
        if (old.SigningPrivateKey is null) throw new NotAdminException("Chỉ quản trị viên mới được thực hiện thao tác này");
        if ((await admin.GetAdminStateAsync(ct).ConfigureAwait(false)).HasCatalog) throw new InvalidOperationException(ServerNotEmpty);

        var root = old.Store.Root;
        var cat = old.Catalog;
        int blobs = 0, docs = 0, data = 0, accounts = 0;

        foreach (var e in cat.Packages)
        {
            progress?.Report($"Đang tải lên {e.Id} {e.Version}…");
            await using (var f = File.OpenRead(Path.Combine(root, "vault", "packages", e.BlobFile)))
                await admin.UploadBlobAsync(e.BlobFile, e.Sha256.ToLowerInvariant(), f, ct).ConfigureAwait(false);
            blobs++;
            var docDir = PackageBuilder.DocsDirFor(e, root);
            if (Directory.Exists(docDir))
                foreach (var file in Directory.GetFiles(docDir))
                {
                    await using var f = File.OpenRead(file);
                    await admin.UploadDocAsync(e.Id, e.Version, Path.GetFileName(file), f, ct).ConfigureAwait(false);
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

        foreach (var u in old.Store.Meta.Users.Where(u => !string.Equals(u.Username, old.Username, StringComparison.OrdinalIgnoreCase)))
        {
            progress?.Report($"Đang tạo tài khoản {u.Username}…");
            await admin.PushAccountAsync(new AccountPush(u.Username, u.Role == UserRole.Admin ? AccountRole.Admin : AccountRole.Centre, null, tempPassword, true), ct).ConfigureAwait(false);
            accounts++;
        }
        return new PushReport(cat.Packages.Count, blobs, docs, data, accounts);
    }
}
