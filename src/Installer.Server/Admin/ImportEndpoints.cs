using Installer.Core.Scanning;
using Installer.Core.Server;
using Installer.Core.Vault;
using Installer.Server.Auth;
using Installer.Server.Data;
using Installer.Server.Logging;
using Installer.Server.Machines;
using Installer.Server.Vault;

namespace Installer.Server.Admin;

/// <summary>Admin-only writes for importing a folder vault: they keep the original user names and are repeatable
/// (logs by id, scan-book lines by content), so an interrupted import can simply be run again.</summary>
public static class ImportEndpoints
{
    const int MaxUser = 128;   // the account name limit (AccountAdminEndpoints.MaxName)

    static bool BadUser(string? u) => string.IsNullOrWhiteSpace(u) || u.Length > MaxUser;

    /// <summary>The machines of the current Dữ liệu tổng; a blob that cannot be opened or verified still counts as data (1).</summary>
    static int MasterCount(ServerDb db, ServerVault vault)
    {
        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT json, sig FROM master WHERE slot='current'";
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return 0;
        if (vault.SigningPublicSpki is not { } pub) return 1;
        try { return MasterSigner.Open(r.GetString(0), r.GetString(1), pub).Machines.Count; }
        catch (MasterTamperedException) { return 1; }
    }

    public static void MapImportEndpoints(this WebApplication app)
    {
        var g = app.MapAdmin().MapGroup("/import");

        g.MapGet("/live", (ServerDb db, ServerVault vault) =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM repairs";
            return Results.Ok(new { master = MasterCount(db, vault), repairs = Convert.ToInt32(cmd.ExecuteScalar()) });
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
