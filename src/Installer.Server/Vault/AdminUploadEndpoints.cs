using Installer.Core.Server;
using Installer.Core.Vault;
using Installer.Server.Auth;
using Microsoft.AspNetCore.Http.Features;

namespace Installer.Server.Vault;

public static class AdminUploadEndpoints
{
    public static void MapAdminUploads(this WebApplication app)
    {
        var g = app.MapAuthorized().MapGroup("/admin");
        g.AddEndpointFilter(async (ctx, next) =>
            ctx.HttpContext.CurrentSession().Role == AccountRole.Admin ? await next(ctx) : Results.StatusCode(StatusCodes.Status403Forbidden));

        g.MapGet("/state", (ServerVault v) => Results.Ok(new { hasCatalog = v.Full != null, vaultId = v.VaultId }));

        g.MapPut("/catalog", (CatalogPush p, ServerVault v) => v.Push(p) switch
        {
            PushResult.Ok => Results.NoContent(),
            PushResult.Conflict => Results.StatusCode(StatusCodes.Status409Conflict),
            _ => Results.BadRequest(),
        });

        g.MapPut("/blobs/{blobFile}", async (string blobFile, string? sha256, HttpContext ctx, ServerVault v) =>
        {
            if (!VaultStore.IsSafeFileName(blobFile) || sha256 is not { Length: 64 }) return Results.BadRequest();
            return await Save(ctx, v.BlobPath(blobFile), sha256);
        });

        g.MapPut("/docs/{packageId}/{version}/{name}", async (string packageId, string version, string name, HttpContext ctx, ServerVault v) =>
            VaultStore.IsSafeFileName(packageId) && VaultStore.IsSafeFileName(version) && VaultStore.IsSafeFileName(name)
                ? await Save(ctx, Path.Combine(v.DocsDir(packageId, version), name), null) : Results.BadRequest());

        g.MapPut("/data/{packageId}/{**relativePath}", async (string packageId, string? relativePath, HttpContext ctx, ServerVault v) =>
        {
            if (!VaultStore.IsSafeFileName(packageId) || string.IsNullOrEmpty(relativePath)) return Results.BadRequest();
            var root = Path.GetFullPath(v.DataDir(packageId)) + Path.DirectorySeparatorChar;
            var dest = Path.GetFullPath(Path.Combine(root, relativePath));
            return Path.IsPathRooted(relativePath) || !dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                ? Results.BadRequest() : await Save(ctx, dest, null);
        });

        g.MapPost("/accounts", (AccountPush a, HttpContext ctx, Accounts accounts) =>
        {
            if (string.IsNullOrWhiteSpace(a.Username) || string.IsNullOrEmpty(a.Password)) return Results.BadRequest();
            // Like the portable vault: no self-demotion, and at least one admin always remains.
            if (a.Role != AccountRole.Admin && accounts.RoleOf(a.Username) == AccountRole.Admin
                && (string.Equals(a.Username, ctx.CurrentSession().Username, StringComparison.OrdinalIgnoreCase) || accounts.AdminCount() <= 1))
                return Results.BadRequest();
            accounts.Upsert(a.Username, a.Role, a.Unit, a.Password, a.MustChange);
            return Results.NoContent();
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
