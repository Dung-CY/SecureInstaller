using System.Globalization;
using System.Text.Json;
using Installer.Core;
using Installer.Core.Model;
using Installer.Core.Scanning;
using Installer.Core.Server;
using Installer.Server.Auth;
using Installer.Server.Data;
using Installer.Server.Logging;

namespace Installer.Server.Machines;

/// <summary>Attendance: which days a machine was on. The background part has no account, so reporting is open to every machine; it can only
/// add a little and reads nothing back.</summary>
public static class PresenceEndpoints
{
    internal const int MaxText = 500, MaxLogs = 50, MaxBytes = 1024 * 1024, KeepDays = 400, WindowDays = 30;
    /// <summary>New machines one day may bring: a flood from one PC stops here instead of filling the disk.</summary>
    public static int MaxPerDay { get; set; } = 20_000;
    const string Day = "yyyy-MM-dd";

    static readonly HashSet<string> Actions = new()
    {
        "scan", ScanBookEntry.LogAction, "driver-missing", "driver-seen", "driver-problem", "driver-problem-fixed",
    };

    static bool Bad(PresenceReport? r) => r is null || string.IsNullOrWhiteSpace(r.Host) || r.Host.Length > MaxText || r.Unit?.Length > MaxText
        || r.Ids is null || r.Ids.Length > MaxText || MachineIds.Parse(r.Ids) is { Serial: "", Mac: "", Disk: "" }
        || r.Logs is { } l && (l.Length > MaxLogs || l.Any(u => u is null || string.IsNullOrEmpty(u.Id) || u.Entry is null || !Actions.Contains(u.Entry.Action)));

    public static void MapPresence(this WebApplication app)
    {
        app.MapPost("/api/presence", async (HttpContext ctx, ServerDb db, TimeProvider clock) =>
        {
            if (ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = MaxBytes;
            PresenceReport? r;
            try { r = await ctx.Request.ReadFromJsonAsync<PresenceReport>(); }
            catch (JsonException) { return Results.BadRequest(); }
            if (Bad(r)) return Results.BadRequest();

            var today = clock.GetLocalNow().Date;
            using (var c = db.Open())
            using (var tx = c.BeginTransaction(deferred: false))
            {
                using var cmd = c.CreateCommand();
                cmd.Transaction = tx;
                cmd.Parameters.AddWithValue("$d", today.ToString(Day, CultureInfo.InvariantCulture));
                cmd.Parameters.AddWithValue("$old", today.AddDays(-KeepDays).ToString(Day, CultureInfo.InvariantCulture));
                cmd.Parameters.AddWithValue("$m", MachineSystemCompare.Canon(r!.Ids));
                cmd.Parameters.AddWithValue("$max", MaxPerDay);
                cmd.Parameters.AddWithValue("$j", JsonSerializer.Serialize(new PresenceRow(r.Ids, r.Host, r.Unit, default, []), Json.Options));
                cmd.CommandText = """
                    DELETE FROM presence WHERE day < $old;
                    UPDATE presence SET json = $j WHERE machine = $m AND day = $d;
                    INSERT INTO presence(machine, day, json) SELECT $m, $d, $j
                        WHERE NOT EXISTS (SELECT 1 FROM presence WHERE machine = $m AND day = $d)
                          AND (SELECT COUNT(*) FROM presence WHERE day = $d) < $max;
                    SELECT COUNT(*) FROM presence WHERE machine = $m AND day = $d;
                    """;
                var counted = Convert.ToInt64(cmd.ExecuteScalar()) > 0;
                tx.Commit();
                if (!counted) return Results.StatusCode(StatusCodes.Status429TooManyRequests);
            }
            if (r.Logs is { Length: > 0 } logs) LogEndpoints.Insert(db, logs, Strings.BackgroundUser);
            return Results.NoContent();
        });

        app.MapAuthorized().MapGet("/machines/presence", (HttpContext ctx, ServerDb db, TimeProvider clock) =>
        {
            if (ctx.CurrentSession().Role is not (AccountRole.Admin or AccountRole.Centre)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var from = DateOnly.FromDateTime(clock.GetLocalNow().Date).AddDays(1 - WindowDays);
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT machine, day, json FROM presence ORDER BY machine, day DESC";
            using var rd = cmd.ExecuteReader();
            var list = new List<PresenceRow>();
            string? machine = null;
            while (rd.Read())
            {
                var day = DateOnly.ParseExact(rd.GetString(1), Day, CultureInfo.InvariantCulture);
                if (rd.GetString(0) != machine)   // newest first: its name and unit are the current ones
                {
                    machine = rd.GetString(0);
                    list.Add(JsonSerializer.Deserialize<PresenceRow>(rd.GetString(2), Json.Options)! with { Last = day, Days = new() });
                }
                if (day >= from) list[^1].Days.Add(day);
            }
            return Results.Ok(list);
        });
    }
}
