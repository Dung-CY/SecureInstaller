using System.Text.Json;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Scanning;
using Installer.Core.Server;
using Installer.Server.Auth;
using Installer.Server.Data;
using Installer.Server.Machines;

namespace Installer.Server.Logging;

public static class LogEndpoints
{
    public static void MapLogEndpoints(this WebApplication app)
    {
        var g = app.MapAuthorized();

        // Re-sent entries are ignored by Id, so a batch retried after a lost reply is not duplicated.
        g.MapPost("/logs", (LogUpload[] batch, HttpContext ctx, ServerDb db) =>
            batch.Any(u => string.IsNullOrEmpty(u.Id)) ? Results.BadRequest() : Insert(db, batch, ctx.CurrentSession().Username));
    }

    /// <summary>The scan-book line of a scan made while the server was unreachable; null for every other entry.</summary>
    static ScanBookEntry? QueuedScan(LogEntry e)
    {
        if (e.Action != ScanBookEntry.LogAction || e.Detail is null) return null;
        try { return JsonSerializer.Deserialize<ScanBookEntry>(e.Detail, Json.Options); }
        catch (JsonException) { return null; }
    }

    /// <summary>INSERT OR IGNORE by id; <paramref name="user"/> null keeps each entry's own user name (admin import).</summary>
    internal static IResult Insert(ServerDb db, LogUpload[] batch, string? user)
    {
        var accepted = 0;
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT OR IGNORE INTO logs(id, ts, username, json) VALUES($i, $t, $u, $j)";
        foreach (var u in batch)
        {
            var entry = user is null ? u.Entry : u.Entry with { Username = user };
            if (user is not null && QueuedScan(entry) is { } scan && MachineEndpoints.ScanJson(scan, user) is { } line)
            {
                MachineEndpoints.InsertScanOnce(c, tx, scan, line, user);
                accepted++;
                continue;
            }
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$i", u.Id);
            // UTC: clients send their own offsets, and the log reader filters and sorts ts as text.
            cmd.Parameters.AddWithValue("$t", entry.Ts.ToUniversalTime().ToString("o"));
            cmd.Parameters.AddWithValue("$u", entry.Username);
            cmd.Parameters.AddWithValue("$j", JsonSerializer.Serialize(entry, Json.Options));
            accepted += cmd.ExecuteNonQuery();
        }
        tx.Commit();
        return Results.Ok(new { accepted });
    }
}
