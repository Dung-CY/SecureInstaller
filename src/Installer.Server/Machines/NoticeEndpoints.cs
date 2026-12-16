using System.Text.Json;
using Installer.Core;
using Installer.Core.Model;
using Installer.Core.Notices;
using Installer.Core.Scanning;
using Installer.Server.Auth;
using Installer.Server.Data;

namespace Installer.Server.Machines;

/// <summary>Notices: the admin sends, every PC reads them without a login (like presence). The open read never shows who sent a notice.</summary>
public static class NoticeEndpoints
{
    internal const int MaxText = 500, MaxRead = 50, MaxBytes = 64 * 1024, Max = 20, KeepDays = 90;

    static bool BadIds(string? ids) => string.IsNullOrWhiteSpace(ids) || ids.Length > MaxText || MachineIds.Parse(ids) is { Serial: "", Mac: "", Disk: "" };

    static bool ForUnit(Notice n, string unit) =>
        n.Units is not { Count: > 0 } || (unit.Length > 0 && n.Units.Any(u => string.Equals(u, unit, StringComparison.OrdinalIgnoreCase)));

    static List<Notice> All(ServerDb db)
    {
        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT json FROM notices";
        using var rd = cmd.ExecuteReader();
        var list = new List<Notice>();
        while (rd.Read()) list.Add(JsonSerializer.Deserialize<Notice>(rd.GetString(0), Json.Options)!);
        return list.OrderByDescending(n => n.SentAt).ToList();
    }

    public static void MapNotices(this WebApplication app)
    {
        app.MapGet("/api/notices", (string? unit, string? ids, int? days, ServerDb db, TimeProvider clock) =>
        {
            unit = unit?.Trim() ?? "";
            if (unit.Length > MaxText || BadIds(ids) || days is < 0 or > 365) return Results.BadRequest();
            var today = DateOnly.FromDateTime(clock.GetLocalNow().Date);
            var back = days ?? 0;
            var list = All(db).Where(n => ForUnit(n, unit) && n.From <= today && n.To >= today.AddDays(-back)).Take(Max).ToList();
            var m = MachineSystemCompare.Canon(ids!);
            using (var c = db.Open())
            using (var tx = c.BeginTransaction(deferred: false))
            {
                foreach (var n in list.Where(n => n.To >= today))   // received = it was active today
                {
                    using var cmd = c.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = "INSERT OR IGNORE INTO notice_seen(id, machine, read) VALUES($i, $m, 0)";
                    cmd.Parameters.AddWithValue("$i", n.Id);
                    cmd.Parameters.AddWithValue("$m", m);
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
            return Results.Ok(list.Select(n => n with { SentBy = "" }));
        });

        app.MapPost("/api/notices/read", async (HttpContext ctx, ServerDb db) =>
        {
            if (ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = MaxBytes;
            NoticeRead? r;
            try { r = await ctx.Request.ReadFromJsonAsync<NoticeRead>(); }
            catch (JsonException) { return Results.BadRequest(); }
            if (r is null || BadIds(r.Ids) || r.Notices is null || r.Notices.Count > MaxRead || r.Notices.Any(i => string.IsNullOrEmpty(i) || i.Length > MaxText))
                return Results.BadRequest();
            var m = MachineSystemCompare.Canon(r.Ids);
            using var c = db.Open();
            using var tx = c.BeginTransaction(deferred: false);
            foreach (var id in r.Notices.Distinct())
            {
                using var cmd = c.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO notice_seen(id, machine, read) SELECT $i, $m, 1 WHERE EXISTS (SELECT 1 FROM notices WHERE id = $i)
                    ON CONFLICT(id, machine) DO UPDATE SET read = 1;
                    """;
                cmd.Parameters.AddWithValue("$i", id);
                cmd.Parameters.AddWithValue("$m", m);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
            return Results.NoContent();
        });

        var g = app.MapAdmin();

        g.MapGet("/notices", (ServerDb db) =>
        {
            var counts = new Dictionary<string, (int Received, int Read)>();
            using (var c = db.Open())
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT id, COUNT(*), COALESCE(SUM(read), 0) FROM notice_seen GROUP BY id";
                using var rd = cmd.ExecuteReader();
                while (rd.Read()) counts[rd.GetString(0)] = (rd.GetInt32(1), rd.GetInt32(2));
            }
            return Results.Ok(All(db).Select(n => new NoticeAdminRow(n, counts.GetValueOrDefault(n.Id).Received, counts.GetValueOrDefault(n.Id).Read)));
        });

        g.MapPost("/notices", (NoticeDraft? d, HttpContext ctx, ServerDb db, TimeProvider clock) =>
        {
            if (d is null || NoticeDraft.Check(d) is not null
                || d.Units is { } us && (us.Count > MaxText || us.Any(u => u is null || u.Length > MaxText))) return Results.BadRequest();
            var n = new Notice("N" + Guid.NewGuid().ToString("N"), d.Title.Trim(), d.Body.Trim(), d.Important, d.From, d.To, d.Units, clock.GetUtcNow(), ctx.CurrentSession().Username);
            var old = DateOnly.FromDateTime(clock.GetLocalNow().Date).AddDays(-KeepDays);
            using var c = db.Open();
            using var tx = c.BeginTransaction(deferred: false);
            var gone = All(db).Where(x => x.To < old).Select(x => x.Id).ToList();
            foreach (var id in gone) Delete(c, tx, id);
            using (var cmd = c.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO notices(id, json) VALUES($i, $j)";
                cmd.Parameters.AddWithValue("$i", n.Id);
                cmd.Parameters.AddWithValue("$j", JsonSerializer.Serialize(n, Json.Options));
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
            return Results.Ok(n);
        });

        g.MapDelete("/notices/{id}", (string id, ServerDb db) =>
        {
            using var c = db.Open();
            using var tx = c.BeginTransaction(deferred: false);
            var found = Delete(c, tx, id);
            tx.Commit();
            return found ? Results.NoContent() : Results.NotFound();
        });
    }

    static bool Delete(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction tx, string id)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.Parameters.AddWithValue("$i", id);
        cmd.CommandText = "DELETE FROM notice_seen WHERE id = $i; DELETE FROM notices WHERE id = $i; SELECT changes();";   // changes() = the notice row
        return Convert.ToInt64(cmd.ExecuteScalar()) > 0;
    }
}
