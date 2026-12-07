using System.Text.Json;
using Installer.Core.Scanning;
using Installer.Core.Server;
using Installer.Server.Auth;
using Installer.Server.Data;
using Installer.Server.Logging;
using Installer.Server.Machines;

namespace Installer.Server.Admin;

/// <summary>Admin-only writes for importing a folder vault: they keep the original user names and are repeatable
/// (logs by id, scan-book lines by content), so an interrupted import can simply be run again.</summary>
public static class ImportEndpoints
{
    const int MaxUser = 64;

    static bool BadUser(string? u) => string.IsNullOrWhiteSpace(u) || u.Length > MaxUser;

    // shortcut: counts the unverified current blob (the import only needs "is there data"), upgrade if a count must be trusted.
    static int MasterCount(ServerDb db)
    {
        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT json FROM master WHERE slot='current'";
        if (cmd.ExecuteScalar() is not string json) return 0;
        using var doc = JsonDocument.Parse(json);
        foreach (var p in doc.RootElement.EnumerateObject())
            if (p.Name.Equals("machines", StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.Array) return p.Value.GetArrayLength();
        return 0;
    }

    public static void MapImportEndpoints(this WebApplication app)
    {
        var g = app.MapAdmin().MapGroup("/import");

        g.MapGet("/live", (ServerDb db) =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM repairs";
            return Results.Ok(new { master = MasterCount(db), repairs = Convert.ToInt32(cmd.ExecuteScalar()) });
        });

        g.MapPost("/logs", (LogUpload[]? batch, ServerDb db) =>
            MachineEndpoints.BadBatch(batch) || batch!.Any(u => string.IsNullOrEmpty(u.Id) || u.Entry is null || BadUser(u.Entry.Username))
                ? Results.BadRequest() : LogEndpoints.Insert(db, batch!, null));

        g.MapPost("/scanbook", (ScanBookEntry[]? batch, ServerDb db) =>
        {
            if (MachineEndpoints.BadBatch(batch) || batch!.Any(e => BadUser(e.User))) return Results.BadRequest();
            var rows = batch!.Select(e => (e, json: MachineEndpoints.ScanJson(e, e.User))).ToList();
            if (rows.Any(r => r.json is null)) return Results.BadRequest();
            var accepted = 0;
            using var c = db.Open();
            using var tx = c.BeginTransaction(deferred: false);
            foreach (var (e, json) in rows) accepted += MachineEndpoints.InsertScanOnce(c, tx, e, json!, e.User);
            tx.Commit();
            return Results.Ok(new { accepted });
        });
    }
}
