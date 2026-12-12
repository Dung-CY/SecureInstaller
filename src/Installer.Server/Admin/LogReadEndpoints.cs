using System.Text.Json;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Server.Auth;
using Installer.Server.Data;

namespace Installer.Server.Admin;

/// <summary>Nhật ký and Lịch sử quét (<c>action=scan</c>) for the Admin: newest first, filtered and paged in SQL.</summary>
public static class LogReadEndpoints
{
    const int DefaultTake = 200, MaxTake = 1000;

    public static void MapLogRead(this WebApplication app)
    {
        app.MapAdmin().MapGet("/logs", (DateTimeOffset? from, DateTimeOffset? to, string? action, string? user, string? host, int? skip, int? take, ServerDb db) =>
        {
            int n = take ?? DefaultTake, s = skip ?? 0;
            if (n is < 1 or > MaxTake || s < 0) return Results.BadRequest();
            using var c = db.Open();
            using var q = c.CreateCommand();
            var where = new List<string>();
            void Add(string clause, string name, object value) { where.Add(clause); q.Parameters.AddWithValue(name, value); }
            // ts is stored in UTC "o" format, so text comparison is time comparison.
            if (from is { } f) Add("ts >= $f", "$f", f.ToUniversalTime().ToString("o"));
            if (to is { } t) Add("ts <= $t", "$t", t.ToUniversalTime().ToString("o"));
            if (!string.IsNullOrEmpty(user)) Add("username = $u COLLATE NOCASE", "$u", user);
            // Action and host live only in the JSON: json_extract keeps the filter in SQL so paging stays exact (action has an index, host is a scan).
            if (!string.IsNullOrEmpty(action)) Add(ServerDb.LogAction + " = $a", "$a", action);
            if (!string.IsNullOrEmpty(host)) Add("json_extract(json, '$.hostname') = $h COLLATE NOCASE", "$h", host);
            q.CommandText = "SELECT json FROM logs" + (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "")
                + " ORDER BY ts DESC, rowid DESC LIMIT $n OFFSET $s";
            q.Parameters.AddWithValue("$n", n);
            q.Parameters.AddWithValue("$s", s);
            using var r = q.ExecuteReader();
            var list = new List<LogEntry>();
            while (r.Read()) list.Add(JsonSerializer.Deserialize<LogEntry>(r.GetString(0), Json.Options)!);
            return Results.Ok(list);
        });
    }
}
