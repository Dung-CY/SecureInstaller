using Blob = Installer.Core.Scanning.MasterBlob;
using Installer.Core.Server;
using Installer.Core.Vault;
using Installer.Server.Auth;
using Installer.Server.Data;
using Installer.Server.Vault;
using Microsoft.Data.Sqlite;

namespace Installer.Server.Machines;

/// <summary>Dữ liệu tổng as one admin-signed blob. Only a blob that verifies with the vault signing key is stored; the previous valid one is kept as the backup.</summary>
public static class MasterEndpoints
{
    const int MaxChars = 32 * 1024 * 1024;

    static SqliteCommand Cmd(SqliteConnection c, SqliteTransaction? tx, string sql, params (string, object)[] ps)
    {
        var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (k, v) in ps) cmd.Parameters.AddWithValue(k, v);
        return cmd;
    }

    static MasterBlob? Slot(SqliteConnection c, SqliteTransaction? tx, string slot)
    {
        using var r = Cmd(c, tx, "SELECT json, sig FROM master WHERE slot=$s", ("$s", slot)).ExecuteReader();
        return r.Read() ? new(r.GetString(0), r.GetString(1)) : null;
    }

    static void Put(SqliteConnection c, SqliteTransaction tx, string slot, MasterBlob b) =>
        Cmd(c, tx, "INSERT INTO master(slot, json, sig) VALUES($s, $j, $g) ON CONFLICT(slot) DO UPDATE SET json=$j, sig=$g",
            ("$s", slot), ("$j", b.Json), ("$g", b.SigB64)).ExecuteNonQuery();

    static bool Valid(MasterBlob? b, byte[] pub)
    {
        if (b is null) return false;
        try { Blob.Open(b.Json, b.SigB64, pub); return true; } catch (MasterTamperedException) { return false; }
    }

    // The new blob becomes current; the old current moves to the backup only while it still verifies.
    static void Install(SqliteConnection c, SqliteTransaction tx, MasterBlob next, byte[] pub)
    {
        var cur = Slot(c, tx, "current");
        if (Valid(cur, pub)) Put(c, tx, "backup", cur!);
        Put(c, tx, "current", next);
    }

    public static void MapMasterEndpoints(this WebApplication app)
    {
        var g = app.MapAuthorized();
        static bool Reads(HttpContext x) => x.CurrentSession().Role is AccountRole.Admin or AccountRole.Centre;
        static bool IsAdmin(HttpContext x) => x.CurrentSession().Role == AccountRole.Admin;
        var forbidden = Results.StatusCode(StatusCodes.Status403Forbidden);

        g.MapGet("/master", (HttpContext ctx, ServerDb db) =>
        {
            if (!Reads(ctx)) return forbidden;
            using var c = db.Open();
            return Slot(c, null, "current") is { } b ? Results.Ok(b) : Results.NotFound();
        });

        g.MapPut("/master", (MasterBlob? blob, HttpContext ctx, ServerDb db, ServerVault vault) =>
        {
            if (!IsAdmin(ctx)) return forbidden;
            if (blob is null || string.IsNullOrEmpty(blob.Json) || string.IsNullOrEmpty(blob.SigB64) || blob.Json.Length > MaxChars) return Results.BadRequest();
            if (vault.SigningPublicSpki is not { } pub) return Results.Conflict("Chưa có kho phần mềm trên máy chủ nên chưa có khóa ký.");
            if (!Valid(blob, pub)) return Results.BadRequest();
            using var c = db.Open();
            using var tx = c.BeginTransaction(deferred: false);
            Install(c, tx, blob, pub);
            tx.Commit();
            return Results.NoContent();
        });

        g.MapGet("/master/backup-info", (HttpContext ctx, ServerDb db, ServerVault vault) =>
        {
            if (!Reads(ctx)) return forbidden;
            using var c = db.Open();
            if (vault.SigningPublicSpki is not { } pub || Slot(c, null, "backup") is not { } b || !Valid(b, pub)) return Results.NotFound();
            var (at, machines) = Blob.Open(b.Json, b.SigB64, pub);
            return Results.Ok(new { savedAt = at, count = machines.Count });
        });

        g.MapPost("/master/restore", (HttpContext ctx, ServerDb db, ServerVault vault) =>
        {
            if (!IsAdmin(ctx)) return forbidden;
            using var c = db.Open();
            using var tx = c.BeginTransaction(deferred: false);
            if (vault.SigningPublicSpki is not { } pub || Slot(c, tx, "backup") is not { } b || !Valid(b, pub)) return Results.NotFound();
            Install(c, tx, b, pub);
            tx.Commit();
            return Results.NoContent();
        });
    }
}
