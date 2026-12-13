using Installer.Core.Server;
using Installer.Core.Vault;
using Installer.Server.Auth;
using Microsoft.AspNetCore.Http.Features;

namespace Installer.Server.Vault;

public static class AdminUploadEndpoints
{
    public static void MapAdminUploads(this WebApplication app)
    {
        var g = app.MapAdmin();

        g.MapGet("/state", (ServerVault v) => Results.Ok(new { hasCatalog = v.Full != null, vaultId = v.VaultId }));

        g.MapPut("/catalog", (CatalogPush p, ServerVault v, Accounts accounts, ILogger<ServerVault> log) =>
        {
            var before = v.Full?.Units ?? new();
            switch (v.Push(p))
            {
                case PushResult.Conflict: return Results.StatusCode(StatusCodes.Status409Conflict);
                case PushResult.Bad: return Results.BadRequest();
            }
            var added = (p.Full.Units ?? new()).Except(before, StringComparer.OrdinalIgnoreCase).ToList();
            // The catalog is already saved: a failure here must not read as "not saved" (the admin can still press "Tạo tài khoản cho các đơn vị").
            try { if (added.Count > 0) accounts.CreateNewUnits(added); }
            catch (Exception ex) { log.LogError(ex, "Accounts of the new units were not created"); }
            return Results.NoContent();
        });

        g.MapPut("/blobs/{blobFile}", async (string blobFile, string? sha256, HttpContext ctx, ServerVault v) =>
        {
            if (!VaultStore.IsSafeFileName(blobFile) || sha256 is not { Length: 64 }) return Results.BadRequest();
            return await Save(ctx, v.BlobPath(blobFile), sha256);
        });

        g.MapPut("/docs/{blobFile}/{name}", async (string blobFile, string name, HttpContext ctx, ServerVault v) =>
            VaultStore.IsSafeFileName(blobFile) && VaultStore.IsSafeFileName(name)
                ? await Save(ctx, Path.Combine(v.DocsDir(blobFile), name), null) : Results.BadRequest());

        g.MapPut("/data/{packageId}/{**relativePath}", async (string packageId, string? relativePath, HttpContext ctx, ServerVault v) =>
        {
            if (!VaultStore.IsSafeFileName(packageId) || string.IsNullOrEmpty(relativePath)) return Results.BadRequest();
            var root = Path.GetFullPath(v.DataDir(packageId)) + Path.DirectorySeparatorChar;
            var dest = Path.GetFullPath(Path.Combine(root, relativePath));
            return Path.IsPathRooted(relativePath) || !dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                ? Results.BadRequest() : await Save(ctx, dest, null);
        });

        g.MapDelete("/blobs/{blobFile}", (string blobFile, ServerVault v) =>
            !VaultStore.IsSafeFileName(blobFile) ? Results.BadRequest() : v.DeleteBlob(blobFile) switch
            {
                BlobDelete.Deleted => Results.NoContent(),
                BlobDelete.Referenced or BlobDelete.InUse => Results.StatusCode(StatusCodes.Status409Conflict),
                _ => Results.NotFound(),
            });
    }

    static async Task<IResult> Save(HttpContext ctx, string dest, string? sha256)
    {
        var limit = ctx.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (limit is { IsReadOnly: false }) limit.MaxRequestBodySize = null;   // blobs run to several GB
        return await ServerVault.SaveAsync(ctx.Request.Body, dest, sha256, ctx.RequestAborted)
            ? Results.NoContent() : Results.BadRequest();
    }
}
