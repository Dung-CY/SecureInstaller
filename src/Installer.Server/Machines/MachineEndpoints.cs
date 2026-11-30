using System.Text.Json;
using Installer.Core;
using Installer.Core.Model;
using Installer.Core.Scanning;
using Installer.Core.Server;
using Installer.Server.Auth;
using Installer.Server.Data;
using Microsoft.Data.Sqlite;

namespace Installer.Server.Machines;

/// <summary>Shared machine lists. Every write is one BEGIN IMMEDIATE transaction (read, apply the Core helper, write), so concurrent clients all land.</summary>
public static class MachineEndpoints
{
    static readonly JsonSerializerOptions J = Json.Options;
    static readonly IResult Forbidden = Results.StatusCode(StatusCodes.Status403Forbidden);

    static bool Reads(SessionRow s) => s.Role is AccountRole.Admin or AccountRole.Centre;
    static bool Admin(SessionRow s) => s.Role == AccountRole.Admin;

    static SqliteCommand Cmd(SqliteConnection c, SqliteTransaction? tx, string sql, params (string, object)[] ps)
    {
        var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (k, v) in ps) cmd.Parameters.AddWithValue(k, v);
        return cmd;
    }

    static List<T> Read<T>(SqliteConnection c, SqliteTransaction? tx, string table, string col)
    {
        using var cmd = Cmd(c, tx, $"SELECT {col} FROM {table} ORDER BY rowid");
        using var r = cmd.ExecuteReader();
        var l = new List<T>();
        while (r.Read()) l.Add(JsonSerializer.Deserialize<T>(r.GetString(0), J)!);
        return l;
    }

    static IResult Get<T>(ServerDb db, HttpContext ctx, string table, string col)
    {
        if (!Reads(ctx.CurrentSession())) return Forbidden;
        using var c = db.Open();
        return Results.Ok(Read<T>(c, null, table, col));
    }

    static void ReplacePending(SqliteConnection c, SqliteTransaction tx, List<PendingEntry> all)
    {
        Cmd(c, tx, "DELETE FROM pending").ExecuteNonQuery();
        foreach (var e in all)
            Cmd(c, tx, "INSERT INTO pending(json, ids, at) VALUES($j, $i, $a)",
                ("$j", JsonSerializer.Serialize(e, J)), ("$i", e.Machine.Ids), ("$a", e.At.ToString("o"))).ExecuteNonQuery();
    }

    public static void MapMachineEndpoints(this WebApplication app)
    {
        var g = app.MapAuthorized();

        g.MapGet("/machines/pending", (HttpContext ctx, ServerDb db) => Get<PendingEntry>(db, ctx, "pending", "json"));
        g.MapPost("/machines/pending", (PendingDto[] add, HttpContext ctx, ServerDb db) =>
        {
            if (ctx.CurrentSession().Role is AccountRole.Guest) return Forbidden;
            using var c = db.Open();
            using var tx = c.BeginTransaction(deferred: false);
            var all = MasterStore.MergePending(Read<PendingEntry>(c, tx, "pending", "json"),
                add.Select(d => new PendingEntry(d.At, d.Source, d.Machine, d.Edited)));
            ReplacePending(c, tx, all);
            tx.Commit();
            return Results.NoContent();
        });
        g.MapPost("/machines/pending/remove", (string[] ids, HttpContext ctx, ServerDb db) =>
        {
            if (!Admin(ctx.CurrentSession())) return Forbidden;
            using var c = db.Open();
            using var tx = c.BeginTransaction(deferred: false);
            var all = Read<PendingEntry>(c, tx, "pending", "json");
            if (MasterStore.RemoveCompatible(all, ids) > 0) ReplacePending(c, tx, all);
            tx.Commit();
            return Results.NoContent();
        });

        g.MapGet("/machines/ignored", (HttpContext ctx, ServerDb db) =>
        {
            if (!Reads(ctx.CurrentSession())) return Forbidden;
            using var c = db.Open();
            using var cmd = Cmd(c, null, "SELECT ids, at FROM ignored ORDER BY rowid");
            using var r = cmd.ExecuteReader();
            var l = new List<IgnoredDto>();
            while (r.Read()) l.Add(new(r.GetString(0), DateTimeOffset.Parse(r.GetString(1))));
            return Results.Ok(l);
        });
        g.MapPost("/machines/ignored", (IgnoredDto[] add, HttpContext ctx, ServerDb db) =>
        {
            if (!Admin(ctx.CurrentSession())) return Forbidden;
            using var c = db.Open();
            using var tx = c.BeginTransaction(deferred: false);
            foreach (var d in add)
                Cmd(c, tx, "INSERT INTO ignored(ids, at) VALUES($i, $a)", ("$i", d.Ids), ("$a", d.At.ToString("o"))).ExecuteNonQuery();
            tx.Commit();
            return Results.NoContent();
        });

        g.MapGet("/machines/removed", (HttpContext ctx, ServerDb db) =>
        {
            if (!Reads(ctx.CurrentSession())) return Forbidden;
            using var c = db.Open();
            return Results.Ok(Read<RemovedDto>(c, null, "removed", "json"));
        });
        g.MapPost("/machines/removed", (RemovedDto[] add, HttpContext ctx, ServerDb db) =>
        {
            if (!Admin(ctx.CurrentSession())) return Forbidden;
            using var c = db.Open();
            using var tx = c.BeginTransaction(deferred: false);
            foreach (var d in add)
                Cmd(c, tx, "INSERT INTO removed(at, json) VALUES($a, $j)", ("$a", d.At.ToString("o")), ("$j", JsonSerializer.Serialize(d, J))).ExecuteNonQuery();
            tx.Commit();
            return Results.NoContent();
        });

        g.MapGet("/repairs", (HttpContext ctx, ServerDb db) => Get<RepairRecord>(db, ctx, "repairs", "json"));
        g.MapPut("/repairs/{id}", (string id, RepairRecord rec, HttpContext ctx, ServerDb db) =>
        {
            if (!Reads(ctx.CurrentSession())) return Forbidden;
            if (rec.Id != id) return Results.BadRequest();
            using var c = db.Open();
            using var tx = c.BeginTransaction(deferred: false);
            Cmd(c, tx, "INSERT INTO repairs(id, json) VALUES($i, $j) ON CONFLICT(id) DO UPDATE SET json=$j",
                ("$i", id), ("$j", JsonSerializer.Serialize(rec, J))).ExecuteNonQuery();
            tx.Commit();
            return Results.NoContent();
        });
        g.MapDelete("/repairs/{id}", (string id, HttpContext ctx, ServerDb db) =>
        {
            if (!Reads(ctx.CurrentSession())) return Forbidden;
            using var c = db.Open();
            using var tx = c.BeginTransaction(deferred: false);
            Cmd(c, tx, "DELETE FROM repairs WHERE id=$i", ("$i", id)).ExecuteNonQuery();
            tx.Commit();
            return Results.NoContent();
        });

        g.MapGet("/scanbook", (HttpContext ctx, ServerDb db) => Get<ScanBookEntry>(db, ctx, "scanbook", "json"));
        g.MapPost("/scanbook", (ScanBookEntry e, HttpContext ctx, ServerDb db) =>
        {
            var s = ctx.CurrentSession();
            e = e with { User = s.Username };
            using var c = db.Open();
            using var tx = c.BeginTransaction(deferred: false);
            Cmd(c, tx, "INSERT INTO scanbook(ts, username, json) VALUES($t, $u, $j)",
                ("$t", e.Ts.ToString("o")), ("$u", s.Username), ("$j", JsonSerializer.Serialize(e, J))).ExecuteNonQuery();
            tx.Commit();
            return Results.NoContent();
        });
    }
}
