using Microsoft.Data.Sqlite;

namespace Installer.Server.Data;

public sealed class ServerDb
{
    /// <summary>The action of a log line: SQLite uses the index only for a query holding exactly this expression.</summary>
    public const string LogAction = "json_extract(json, '$.action')";

    private readonly string _connectionString;

    public ServerDb(string dataDir)
    {
        Directory.CreateDirectory(dataDir);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(dataDir, "secureinstaller.db"),
            Pooling = false
        }.ToString();
    }

    public SqliteConnection Open()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        return c;
    }

    public void EnsureSchema()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"""
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS accounts(username TEXT PRIMARY KEY COLLATE NOCASE, role INT, unit TEXT, pw_salt BLOB, pw_hash BLOB, must_change INT, wrapped_signing_key TEXT, signing_salt TEXT);
            CREATE TABLE IF NOT EXISTS lockouts(username TEXT COLLATE NOCASE, machine_id TEXT, failed INT, locked_until TEXT, PRIMARY KEY(username, machine_id));
            CREATE TABLE IF NOT EXISTS sessions(token TEXT PRIMARY KEY, username TEXT, role INT, unit TEXT, machine TEXT, machine_id TEXT, last_seen TEXT);
            CREATE TABLE IF NOT EXISTS session_locks(username TEXT PRIMARY KEY COLLATE NOCASE, machine TEXT, machine_id TEXT, since TEXT, beat TEXT);
            CREATE TABLE IF NOT EXISTS logs(id TEXT PRIMARY KEY, ts TEXT, username TEXT, json TEXT);
            CREATE INDEX IF NOT EXISTS logs_ts ON logs(ts);
            CREATE INDEX IF NOT EXISTS logs_action_ts ON logs({LogAction}, ts);
            CREATE TABLE IF NOT EXISTS settings(key TEXT PRIMARY KEY, value TEXT);
            CREATE TABLE IF NOT EXISTS pending(json TEXT, ids TEXT, at TEXT);
            CREATE TABLE IF NOT EXISTS ignored(ids TEXT, at TEXT);
            CREATE TABLE IF NOT EXISTS removed(at TEXT, json TEXT);
            CREATE TABLE IF NOT EXISTS repairs(id TEXT PRIMARY KEY, json TEXT);
            CREATE TABLE IF NOT EXISTS scanbook(ts TEXT, username TEXT, json TEXT);
            CREATE TABLE IF NOT EXISTS presence(machine TEXT, day TEXT, json TEXT, PRIMARY KEY(machine, day));
            CREATE TABLE IF NOT EXISTS notices(id TEXT PRIMARY KEY, json TEXT);
            CREATE TABLE IF NOT EXISTS notice_seen(id TEXT, machine TEXT, read INT, PRIMARY KEY(id, machine));
            CREATE INDEX IF NOT EXISTS presence_day ON presence(day);
            CREATE INDEX IF NOT EXISTS ignored_ids_at ON ignored(ids, at);
            CREATE INDEX IF NOT EXISTS removed_at ON removed(at);
            CREATE INDEX IF NOT EXISTS scanbook_ts ON scanbook(ts);
            CREATE TABLE IF NOT EXISTS releases(version TEXT PRIMARY KEY, json TEXT, sig TEXT);
            CREATE TABLE IF NOT EXISTS master(slot TEXT PRIMARY KEY, json TEXT, sig TEXT);
            """;
        cmd.ExecuteNonQuery();
    }
}
