using Installer.Server.Data;

namespace Installer.Server.Tests;

public class ServerDbTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Schema_is_created_once_and_survives_a_second_call()
    {
        var db = new ServerDb(_dir);
        db.EnsureSchema();
        db.EnsureSchema();
        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM sqlite_master WHERE name IN ('accounts','lockouts','sessions','session_locks','logs','settings')";
        Assert.Equal(6L, cmd.ExecuteScalar());
    }

    /// <summary>The admin's driver tabs read one action out of a log of millions of lines: a search in the index, no scan and no sort.</summary>
    [Fact]
    public void Logs_of_one_action_are_found_by_index_in_a_database_made_before_it()
    {
        var db = new ServerDb(_dir);
        db.EnsureSchema();
        using (var old = db.Open())
        using (var drop = old.CreateCommand())
        {
            drop.CommandText = "DROP INDEX IF EXISTS logs_action_ts; INSERT INTO logs VALUES('1', '2026-12-10T00:00:00.0000000Z', 'u', '{\"action\":\"driver-missing\"}')";
            drop.ExecuteNonQuery();
        }
        db.EnsureSchema();

        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "EXPLAIN QUERY PLAN SELECT json FROM logs WHERE ts >= $f AND " + ServerDb.LogAction + " = $a ORDER BY ts DESC, rowid DESC LIMIT $n OFFSET $s";
        foreach (var (n, v) in new (string, object)[] { ("$f", "2026-09-10T00:00:00.0000000Z"), ("$a", "driver-missing"), ("$n", 1000), ("$s", 0) }) cmd.Parameters.AddWithValue(n, v);
        using var r = cmd.ExecuteReader();
        var plan = new List<string>();
        while (r.Read()) plan.Add(r.GetString(3));
        Assert.StartsWith("SEARCH logs USING INDEX logs_action_ts (<expr>=? AND ts>?)", Assert.Single(plan));
    }

    [Fact]
    public async Task Ping_answers()
    {
        using var f = TestServer.Create(_dir);
        var body = await f.CreateClient().GetStringAsync("/api/ping");
        Assert.Contains("\"ok\":true", body);
        Assert.True(File.Exists(Path.Combine(_dir, "secureinstaller.db")));
    }
}
