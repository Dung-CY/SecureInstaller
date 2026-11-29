using System.Text.Json;
using Installer.Core.Install;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Server;
using Installer.Core.Vault;
using Installer.Server.Auth;
using Installer.Server.Data;

namespace Installer.Server.Vault;

/// <summary>What a signed-in account may download. Every package route re-checks visibility against the stored catalog.</summary>
public static class ClientEndpoints
{
    public static void MapClientEndpoints(this WebApplication app)
    {
        var slots = new SemaphoreSlim(app.Services.GetRequiredService<ServerOptions>().MaxConcurrentDownloads);
        var g = app.MapAuthorized();

        g.MapGet("/catalog", (HttpContext ctx, ServerVault v) =>
            v.Full is { } full && v.HeaderJson is { } h && v.HeaderSigB64 is { } sig
                ? Results.Ok(CatalogHeader.View(h, sig, full, ctx.CurrentSession().Role)) : Results.NotFound());

        g.MapGet("/packages/{id}/{version}/key", (string id, string version, HttpContext ctx, ServerVault v, ServerDb db) =>
            Visible(id, version, ctx, v, out var e) ?? KeyReply(e!.KeyB64, e, "key", ctx, db));

        g.MapGet("/packages/{id}/{version}/docskey", (string id, string version, HttpContext ctx, ServerVault v, ServerDb db) =>
            Visible(id, version, ctx, v, out var e) ?? KeyReply(e!.DocsKeyB64 ?? e.KeyB64, e, "docs", ctx, db));

        g.MapGet("/packages/{id}/{version}/blob", (string id, string version, HttpContext ctx, ServerVault v) =>
        {
            if (Visible(id, version, ctx, v, out var e) is { } no) return no;
            var path = v.BlobPath(e!.BlobFile);
            if (!File.Exists(path)) return Results.NotFound();
            if (!slots.Wait(0))
            {
                ctx.Response.Headers.RetryAfter = "10";
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
            // The slot is freed when the response has been written or has failed (client gone included).
            return new SlotFile(Results.File(path, "application/octet-stream", enableRangeProcessing: true), slots);
        });

        g.MapGet("/packages/{id}/{version}/docs/{name}", (string id, string version, string name, HttpContext ctx, ServerVault v) =>
        {
            if (Visible(id, version, ctx, v, out var e) is { } no) return no;
            if (!VaultStore.IsSafeFileName(name)) return Results.BadRequest();
            var path = Path.Combine(v.DocsDir(e!), name);
            return File.Exists(path) ? Results.File(path, "application/octet-stream") : Results.NotFound();
        });

        g.MapGet("/packages/{id}/data/files", (string id, string? unit, HttpContext ctx, ServerVault v) =>
        {
            if (DataOf(id, ctx, v, out var e) is { } no) return no;
            try { return Results.Ok(Required(e!, UnitOf(ctx, unit), v)); }
            catch (InvalidDataException ex) { return Results.Text(ex.Message, statusCode: StatusCodes.Status422UnprocessableEntity); }
        });

        g.MapGet("/packages/{id}/data/file", (string id, string? path, string? unit, HttpContext ctx, ServerVault v) =>
        {
            if (DataOf(id, ctx, v, out var e) is { } no) return no;
            if (string.IsNullOrEmpty(path)) return Results.BadRequest();
            try
            {
                var want = path.Replace('/', '\\');
                if (!Required(e!, UnitOf(ctx, unit), v).Contains(want, StringComparer.OrdinalIgnoreCase)) return Results.NotFound();
                var file = Path.Combine(v.DataDir(id), want);
                return File.Exists(file) ? Results.File(file, "application/octet-stream") : Results.NotFound();
            }
            catch (InvalidDataException ex) { return Results.Text(ex.Message, statusCode: StatusCodes.Status422UnprocessableEntity); }
        });
    }

    // A Unit account is limited to its own unit, whatever it asks for.
    static string? UnitOf(HttpContext ctx, string? asked) =>
        ctx.CurrentSession() is { Role: AccountRole.Unit } s ? s.Unit : asked;

    static IReadOnlyList<string> Required(PackageEntry e, string? unit, ServerVault v) =>
        e.Data is null ? Array.Empty<string>() : DataCopier.RequiredFiles(v.DataDir(e.Id), e.Data, unit);

    /// <summary>Null when the package exists and the session's role may see it; otherwise the 404/403 answer.</summary>
    static IResult? Visible(string id, string version, HttpContext ctx, ServerVault v, out PackageEntry? entry)
    {
        entry = v.Full?.Packages.FirstOrDefault(p => p.Id == id && p.Version == version);
        if (entry is null) return Results.NotFound();
        return PackageVisibility.Visible(entry, ctx.CurrentSession().Role) ? null : Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    // DuLieu belongs to the package id, not a version: use the newest visible entry of that id.
    static IResult? DataOf(string id, HttpContext ctx, ServerVault v, out PackageEntry? entry)
    {
        var all = v.Full?.Packages.Where(p => p.Id == id).ToList() ?? new();
        if (all.Count == 0) { entry = null; return Results.NotFound(); }
        entry = all.LastOrDefault(p => PackageVisibility.Visible(p, ctx.CurrentSession().Role));
        return entry is null ? Results.StatusCode(StatusCodes.Status403Forbidden) : null;
    }

    static IResult KeyReply(string key, PackageEntry e, string detail, HttpContext ctx, ServerDb db)
    {
        var s = ctx.CurrentSession();
        var now = DateTimeOffset.UtcNow;
        var entry = new LogEntry(now, s.Username, s.Machine, null, "key", e.Id, e.Version, "ok", null, detail);
        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO logs(id, ts, username, json) VALUES($i, $t, $u, $j)";
        cmd.Parameters.AddWithValue("$i", Guid.NewGuid().ToString());
        cmd.Parameters.AddWithValue("$t", now.ToString("o"));
        cmd.Parameters.AddWithValue("$u", s.Username);
        cmd.Parameters.AddWithValue("$j", JsonSerializer.Serialize(entry, Json.Options));
        cmd.ExecuteNonQuery();
        return Results.Ok(new { keyB64 = key });
    }

    sealed class SlotFile(IResult inner, SemaphoreSlim slots) : IResult
    {
        public async Task ExecuteAsync(HttpContext ctx)
        {
            try { await inner.ExecuteAsync(ctx); }
            finally { slots.Release(); }
        }
    }
}
