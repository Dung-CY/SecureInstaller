using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Installer.Core.Model;
using Installer.Core.Server;
using Installer.Core.Versioning;
using Installer.Server.Auth;
using Installer.Server.Data;
using Installer.Server.Vault;
using Microsoft.AspNetCore.Http.Features;

namespace Installer.Server.Admin;

/// <summary>Signed app releases and the signed server list. Clients read /api/app/* and /api/server-config before login, so those
/// three routes are open and give out nothing but signed data and the zip; uploads need an Admin session.</summary>
public static class AppReleaseEndpoints
{
    // Releases and the server list are rare admin actions: one lock keeps the version check, the file move and the row together.
    static readonly object Gate = new();
    // { json, sigB64 } as the HTTP API and ServerClient write it (web defaults), not the snake_case of signed documents.
    static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);
    const int ConfigMaxBytes = 64 * 1024;
    public const string ManifestHeader = AppRelease.ManifestHeader;   // base64 of the manifest JSON
    public const string SignatureHeader = AppRelease.SignatureHeader;

    public static void MapAppReleases(this WebApplication app)
    {
        var slots = app.Services.GetRequiredService<OpenDownloadSlots>();
        var appDir = Path.Combine(app.Services.GetRequiredService<ServerOptions>().DataDir, "app");

        if (Directory.Exists(appDir))   // uploads a crash or kill left behind
            foreach (var f in Directory.GetFiles(appDir, "upload-*.tmp")) try { File.Delete(f); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }

        // Open routes.
        app.MapGet("/api/app/latest", (ServerDb db, ServerVault v) => Latest(db, v) is { } r ? Results.Ok(new SignedJson(r.Json, r.Sig)) : Results.NotFound());

        app.MapGet("/api/app/package/{version}", (string version, HttpContext ctx, ServerDb db, ServerVault v) =>
        {
            if (!AppRelease.IsValidVersion(version) || Find(db, v, version) is null) return Results.NotFound();
            var path = Path.Combine(appDir, version + ".zip");
            return File.Exists(path) ? slots.Serve(path, ctx) : Results.NotFound();
        });

        app.MapGet("/api/server-config", (ServerDb db) => StoredConfig(db) is { } c ? Results.Ok(c) : Results.NotFound());

        // Admin routes.
        var g = app.MapAdmin();

        // The signed manifest rides in two headers (a few hundred bytes of base64): a query string ends up in request logs and URL limits, and a body is taken by the zip.
        g.MapPut("/app", async (HttpContext ctx, ServerVault v, ServerDb db, ServerOptions o) =>
        {
            if (v.SigningPublicSpki is not { } pub) return NoVault();
            AppRelease? r;
            string json, sig = ctx.Request.Headers[SignatureHeader].ToString();
            try { json = Encoding.UTF8.GetString(Convert.FromBase64String(ctx.Request.Headers[ManifestHeader].ToString())); }
            catch (FormatException) { return Results.BadRequest(); }
            if ((r = AppRelease.Open(json, sig, pub)) is null) return Results.BadRequest();
            if (r.Size > o.MaxAppZipBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            if (!Acceptable(db, v, r.Version, json, sig)) return Results.StatusCode(StatusCodes.Status409Conflict);

            var limit = ctx.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (limit is { IsReadOnly: false }) limit.MaxRequestBodySize = null;
            Directory.CreateDirectory(appDir);
            var tmp = Path.Combine(appDir, "upload-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long total = 0;
                await using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                {
                    var buf = new byte[81920];
                    int n;
                    while ((n = await ctx.Request.Body.ReadAsync(buf, ctx.RequestAborted)) > 0)
                    {
                        total += n;
                        if (total > r.Size) return Results.BadRequest();
                        hash.AppendData(buf, 0, n);
                        await fs.WriteAsync(buf.AsMemory(0, n), ctx.RequestAborted);
                    }
                    await fs.FlushAsync(ctx.RequestAborted);
                    fs.Flush(true);   // on disk before the move makes it the release
                }
                if (total != r.Size || !string.Equals(Convert.ToHexString(hash.GetHashAndReset()), r.Sha256, StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest();

                lock (Gate)
                {
                    if (!Acceptable(db, v, r.Version, json, sig)) return Results.StatusCode(StatusCodes.Status409Conflict);
                    var dest = Path.Combine(appDir, r.Version + ".zip");
                    var repair = Find(db, v, r.Version) is not null;   // the identical signed manifest again: replaces a damaged zip
                    try { File.Move(tmp, dest, true); }
                    catch (IOException) { return Results.StatusCode(StatusCodes.Status409Conflict); }   // a download holds the old file
                    if (!repair)
                        try { Insert(db, r.Version, json, sig); }
                        catch { try { File.Delete(dest); } catch { } throw; }
                }
                return Results.NoContent();
            }
            finally { try { File.Delete(tmp); } catch { } }
        });

        g.MapPut("/server-config", async (HttpContext ctx, ServerVault v, ServerDb db, ServerPin pin) =>
        {
            if (v.SigningPublicSpki is not { } pub || v.VaultId is not { } vaultId) return NoVault();
            var ms = new MemoryStream();
            var buf = new byte[8192];
            int n;
            while ((n = await ctx.Request.Body.ReadAsync(buf, ctx.RequestAborted)) > 0)
            {
                if (ms.Length + n > ConfigMaxBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
                ms.Write(buf, 0, n);
            }
            SignedJson? body;
            try { body = JsonSerializer.Deserialize<SignedJson>(ms.ToArray(), Wire); }
            catch (JsonException) { return Results.BadRequest(); }
            if (body is not { Json: { } json, SigB64: { } sig } || ServerList.Open(json, sig, pub) is not { } list) return Results.BadRequest();
            if (!pin.Accepts(list.Config.PinSha256B64)) return Results.BadRequest();   // would lock every client out of this certificate
            // A list for another vault or key would lock every client out of this server.
            if (list.Config.VaultId != vaultId || !CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(list.Config.SigningPublicKeyB64), pub))
                return Results.BadRequest();
            lock (Gate)
            {
                if (StoredConfig(db) is { } cur && ServerList.Open(cur.Json, cur.SigB64, pub) is { } old && list.Version <= old.Version)
                    return Results.StatusCode(StatusCodes.Status409Conflict);
                using var c = db.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "INSERT INTO settings(key, value) VALUES('server_config', $v) ON CONFLICT(key) DO UPDATE SET value=$v";
                cmd.Parameters.AddWithValue("$v", JsonSerializer.Serialize(new SignedJson(json, sig), Wire));
                cmd.ExecuteNonQuery();
            }
            return Results.NoContent();
        });
    }

    static IResult NoVault() => Results.Text(Auth.ClientConfigCommand.NoVault, statusCode: StatusCodes.Status409Conflict);

    static SignedJson? StoredConfig(ServerDb db)
    {
        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT value FROM settings WHERE key='server_config'";
        return cmd.ExecuteScalar() is string s ? JsonSerializer.Deserialize<SignedJson>(s, Wire) : null;
    }

    // Only releases that still verify with the vault's current key count.
    static List<(string Version, string Json, string Sig)> All(ServerDb db, ServerVault v)
    {
        if (v.SigningPublicSpki is not { } pub) return [];
        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT version, json, sig FROM releases";
        using var r = cmd.ExecuteReader();
        var l = new List<(string, string, string)>();
        while (r.Read())
            if (AppRelease.Open(r.GetString(1), r.GetString(2), pub) is { } rel && rel.Version == r.GetString(0)) l.Add((r.GetString(0), r.GetString(1), r.GetString(2)));
        return l;
    }

    static (string Version, string Json, string Sig)? Latest(ServerDb db, ServerVault v)
    {
        var all = All(db, v);
        return all.Count == 0 ? null : all.Aggregate((a, b) => VersionComparer.Compare(b.Version, a.Version) > 0 ? b : a);
    }

    static (string Version, string Json, string Sig)? Find(ServerDb db, ServerVault v, string version) =>
        All(db, v).Where(r => r.Version == version).Select(r => ((string, string, string)?)r).FirstOrDefault();

    /// <summary>Higher than the latest, or the identical signed manifest of a version already there (a repair of its zip).</summary>
    static bool Acceptable(ServerDb db, ServerVault v, string version, string json, string sig) =>
        Find(db, v, version) is { } e ? e.Json == json && e.Sig == sig
            : Latest(db, v) is not { } l || VersionComparer.Compare(version, l.Version) > 0;

    static void Insert(ServerDb db, string version, string json, string sig)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT OR REPLACE INTO releases(version, json, sig) VALUES($v, $j, $s)";
        cmd.Parameters.AddWithValue("$v", version);
        cmd.Parameters.AddWithValue("$j", json);
        cmd.Parameters.AddWithValue("$s", sig);
        cmd.ExecuteNonQuery();
        tx.Commit();
    }
}
