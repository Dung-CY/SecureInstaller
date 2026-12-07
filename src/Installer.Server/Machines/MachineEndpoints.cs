using System.Globalization;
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

    internal const int MaxBatch = 500, MaxScanBytes = 16 * 1024, MaxScanList = 32;
    static readonly IResult Bad = Results.BadRequest();

    internal static bool BadBatch<T>(T[]? a) => a is null || a.Length > MaxBatch || a.Any(x => x is null);
    /// <summary>The stored JSON of a scan-book line stamped with <paramref name="user"/>, or null when it is malformed or too big.</summary>
    internal static string? ScanJson(ScanBookEntry? e, string user)
    {
        if (e is null || string.IsNullOrWhiteSpace(e.Host)
            || (e.Macs?.Count ?? 0) > MaxScanList || (e.Disks?.Count ?? 0) > MaxScanList) return null;
        var json = JsonSerializer.Serialize(e with { User = user, Macs = e.Macs ?? new(), Disks = e.Disks ?? new() }, J);
        return json.Length > MaxScanBytes ? null : json;
    }

    /// <summary>Inserts a scan-book line unless an identical one (same ts and JSON) is already there; returns 1 when added.</summary>
    internal static int InsertScanOnce(SqliteConnection c, SqliteTransaction tx, ScanBookEntry e, string json, string user) =>
        Cmd(c, tx, "INSERT INTO scanbook(ts, username, json) SELECT $t, $u, $j WHERE NOT EXISTS (SELECT 1 FROM scanbook WHERE ts=$t AND json=$j)",
            ("$t", e.Ts.ToString("o")), ("$u", user), ("$j", json)).ExecuteNonQuery();

    static bool BadMachine(SystemMachine? m) => m is null || string.IsNullOrWhiteSpace(m.Ids);
    static DateTimeOffset Date(string s) => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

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
        g.MapPost("/machines/pending", (PendingDto[]? add, HttpContext ctx, ServerDb db) =>
        {
            if (ctx.CurrentSession().Role is AccountRole.Guest) return Forbidden;
            if (BadBatch(add) || add!.Any(d => BadMachine(d.Machine))) return Bad;
            using var c = db.Open();
            using var tx = c.BeginTransaction(deferred: false);
            var all = MasterStore.MergePending(Read<PendingEntry>(c, tx, "pending", "json"),
                add.Select(d => new PendingEntry(d.At, d.Source, d.Machine, d.Edited)));
            ReplacePending(c, tx, all);
            tx.Commit();
            return Results.NoContent();
        });
        g.MapPost("/machines/pending/remove", (string[]? ids, HttpContext ctx, ServerDb db) =>
        {
            if (!Admin(ctx.CurrentSession())) return Forbidden;
            if (BadBatch(ids) || ids!.Any(string.IsNullOrWhiteSpace)) return Bad;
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
            while (r.Read()) l.Add(new(r.GetString(0), Date(r.GetString(1))));
            return Results.Ok(l);
        });
        g.MapPost("/machines/ignored", (IgnoredDto[]? add, HttpContext ctx, ServerDb db) =>
        {
            if (!Admin(ctx.CurrentSession())) return Forbidden;
            if (BadBatch(add) || add!.Any(d => string.IsNullOrWhiteSpace(d.Ids))) return Bad;
            using var c = db.Open();
            using var tx = c.BeginTransaction(deferred: false);
            foreach (var d in add)
                Cmd(c, tx, "INSERT INTO ignored(ids, at) SELECT $i, $a WHERE NOT EXISTS (SELECT 1 FROM ignored WHERE ids=$i AND at=$a)", ("$i", d.Ids), ("$a", d.At.ToString("o"))).ExecuteNonQuery();
            tx.Commit();
            return Results.NoContent();
        });

        g.MapGet("/machines/removed", (HttpContext ctx, ServerDb db) =>
        {
            if (!Reads(ctx.CurrentSession())) return Forbidden;
            using var c = db.Open();
            return Results.Ok(Read<RemovedDto>(c, null, "removed", "json"));
        });
        g.MapPost("/machines/removed", (RemovedDto[]? add, HttpContext ctx, ServerDb db) =>
        {
            if (!Admin(ctx.CurrentSession())) return Forbidden;
            if (BadBatch(add) || add!.Any(d => BadMachine(d.Machine))) return Bad;
            using var c = db.Open();
            using var tx = c.BeginTransaction(deferred: false);
            foreach (var d in add)
                Cmd(c, tx, "INSERT INTO removed(at, json) SELECT $a, $j WHERE NOT EXISTS (SELECT 1 FROM removed WHERE at=$a AND json=$j)", ("$a", d.At.ToString("o")), ("$j", JsonSerializer.Serialize(d, J))).ExecuteNonQuery();
            tx.Commit();
            return Results.NoContent();
        });

        g.MapGet("/repairs", (HttpContext ctx, ServerDb db) => Get<RepairRecord>(db, ctx, "repairs", "json"));
        g.MapPut("/repairs/{id}", (string id, RepairRecord? rec, HttpContext ctx, ServerDb db) =>
        {
            if (!Reads(ctx.CurrentSession())) return Forbidden;
            if (rec is null || rec.Id != id) return Results.BadRequest();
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
        g.MapPost("/scanbook", (ScanBookEntry? e, HttpContext ctx, ServerDb db) =>
        {
            var s = ctx.CurrentSession();
            if (ScanJson(e, s.Username) is not { } json) return Bad;
            using var c = db.Open();
            using var tx = c.BeginTransaction(deferred: false);
            Cmd(c, tx, "INSERT INTO scanbook(ts, username, json) VALUES($t, $u, $j)",
                ("$t", e!.Ts.ToString("o")), ("$u", s.Username), ("$j", json)).ExecuteNonQuery();
            tx.Commit();
            return Results.NoContent();
        });
    }
}
