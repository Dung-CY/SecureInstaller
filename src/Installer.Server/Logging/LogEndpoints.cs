using System.Text.Json;
using Installer.Core.Model;
using Installer.Core.Server;
using Installer.Server.Auth;
using Installer.Server.Data;

namespace Installer.Server.Logging;

public static class LogEndpoints
{
    public static void MapLogEndpoints(this WebApplication app)
    {
        var g = app.MapAuthorized();

        // Re-sent entries are ignored by Id, so a batch retried after a lost reply is not duplicated.
        g.MapPost("/logs", (LogUpload[] batch, HttpContext ctx, ServerDb db) =>
        {
            if (batch.Any(u => string.IsNullOrEmpty(u.Id))) return Results.BadRequest();
            var s = ctx.CurrentSession();
            var accepted = 0;
            using var c = db.Open();
            using var tx = c.BeginTransaction();
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR IGNORE INTO logs(id, ts, username, json) VALUES($i, $t, $u, $j)";
            foreach (var u in batch)
            {
                var entry = u.Entry with { Username = s.Username };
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
        });
    }
}
