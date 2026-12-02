using System.Globalization;
using System.Security.Cryptography;
using Installer.Core;
using Installer.Core.Server;
using Installer.Server.Data;

namespace Installer.Server.Auth;

/// <summary>MustChange is read from the account at each request, so it clears as soon as the password is changed.</summary>
public sealed record SessionRow(string Token, string Username, AccountRole Role, string? Unit, string Machine, string MachineId, bool MustChange = false);

/// <summary>Bearer sessions (8 h idle) and the one-machine-per-account lock (heartbeat 60 s, stale after 3 min, same machine may retake).</summary>
public sealed class Sessions(ServerDb db)
{
    public static readonly TimeSpan IdleExpiry = TimeSpan.FromHours(8);
    public static readonly TimeSpan LockExpiry = TimeSpan.FromMinutes(3);

    static string Ts(DateTimeOffset t) => t.ToString("O", CultureInfo.InvariantCulture);
    static DateTimeOffset ParseTs(string s) => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture);

    /// <summary>Takes the account's lock (not for Guest) and opens a session. Throws "busy" when another machine holds a live lock.</summary>
    public string Start(string username, AccountRole role, string? unit, string machine, string machineId, DateTimeOffset now)
    {
        using var c = db.Open();
        // IMMEDIATE: two logins of one account read and write the lock in turn instead of failing with SQLITE_BUSY.
        using var tx = c.BeginTransaction(deferred: false);
        if (role != AccountRole.Guest)
        {
            using var q = c.CreateCommand();
            q.Transaction = tx;
            q.CommandText = "SELECT machine, machine_id, since, beat FROM session_locks WHERE username=$u";
            q.Parameters.AddWithValue("$u", username);
            string since = Ts(now);
            using (var r = q.ExecuteReader())
                if (r.Read() && now - ParseTs(r.GetString(3)) < LockExpiry)
                {
                    if (!string.Equals(r.GetString(1), machineId, StringComparison.OrdinalIgnoreCase))
                    {
                        var s = ParseTs(r.GetString(2));
                        throw new LoginException(new("busy", string.Format(Strings.SessionBusy, username, r.GetString(0), s.ToLocalTime()), s));
                    }
                    since = r.GetString(2);   // re-login on the same machine keeps "since"
                }
            using var w = c.CreateCommand();
            w.Transaction = tx;
            w.CommandText = "INSERT OR REPLACE INTO session_locks(username, machine, machine_id, since, beat) VALUES($u,$m,$i,$s,$b)";
            w.Parameters.AddWithValue("$u", username);
            w.Parameters.AddWithValue("$m", machine);
            w.Parameters.AddWithValue("$i", machineId);
            w.Parameters.AddWithValue("$s", since);
            w.Parameters.AddWithValue("$b", Ts(now));
            w.ExecuteNonQuery();
            // Whoever held a stale lock on another machine loses its token with it.
            using var x = c.CreateCommand();
            x.Transaction = tx;
            x.CommandText = "DELETE FROM sessions WHERE username=$u COLLATE NOCASE AND machine_id<>$i";
            x.Parameters.AddWithValue("$u", username);
            x.Parameters.AddWithValue("$i", machineId);
            x.ExecuteNonQuery();
        }
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        using var i = c.CreateCommand();
        i.Transaction = tx;
        i.CommandText = "INSERT INTO sessions(token, username, role, unit, machine, machine_id, last_seen) VALUES($t,$u,$r,$n,$m,$i,$l)";
        i.Parameters.AddWithValue("$t", token);
        i.Parameters.AddWithValue("$u", username);
        i.Parameters.AddWithValue("$r", (int)role);
        i.Parameters.AddWithValue("$n", (object?)unit ?? DBNull.Value);
        i.Parameters.AddWithValue("$m", machine);
        i.Parameters.AddWithValue("$i", machineId);
        i.Parameters.AddWithValue("$l", Ts(now));
        i.ExecuteNonQuery();
        tx.Commit();
        return token;
    }

    /// <summary>The live session for a token (refreshing last_seen), or null when unknown, idle for 8 h, or when its account
    /// is gone or no longer has the session's role (guests have no account).</summary>
    public SessionRow? Resolve(string token, DateTimeOffset now)
    {
        using var c = db.Open();
        SessionRow row; DateTimeOffset seen; bool orphan;
        using (var q = c.CreateCommand())
        {
            // accounts.username is NOCASE, so the join matches whatever case the session row was written in.
            q.CommandText = "SELECT s.username, s.role, s.unit, s.machine, s.machine_id, s.last_seen, COALESCE(a.must_change, 0), a.role FROM sessions s LEFT JOIN accounts a ON a.username = s.username WHERE s.token=$t";
            q.Parameters.AddWithValue("$t", token);
            using var r = q.ExecuteReader();
            if (!r.Read()) return null;
            row = new(token, r.GetString(0), (AccountRole)r.GetInt32(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt32(6) != 0);
            seen = ParseTs(r.GetString(5));
            orphan = row.Role != AccountRole.Guest && (r.IsDBNull(7) || r.GetInt32(7) != (int)row.Role);
        }
        using var w = c.CreateCommand();
        if (orphan || now - seen >= IdleExpiry)
        {
            w.CommandText = "DELETE FROM sessions WHERE token=$t";
            w.Parameters.AddWithValue("$t", token);
            w.ExecuteNonQuery();
            return null;
        }
        w.CommandText = "UPDATE sessions SET last_seen=$l WHERE token=$t";
        w.Parameters.AddWithValue("$l", Ts(now));
        w.Parameters.AddWithValue("$t", token);
        w.ExecuteNonQuery();
        return row;
    }

    /// <summary>Refreshes the account's lock; false when this machine no longer holds it. Guests hold none.</summary>
    public bool Beat(SessionRow s, DateTimeOffset now)
    {
        if (s.Role == AccountRole.Guest) return true;
        using var c = db.Open();
        using var w = c.CreateCommand();
        w.CommandText = "UPDATE session_locks SET beat=$b WHERE username=$u AND machine_id=$m";
        w.Parameters.AddWithValue("$b", Ts(now));
        w.Parameters.AddWithValue("$u", s.Username);
        w.Parameters.AddWithValue("$m", s.MachineId);
        return w.ExecuteNonQuery() > 0;
    }

    /// <summary>Gỡ khóa: frees the account's lock and ends its sessions, so it can log in from any machine at once.</summary>
    public void Release(string username)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction(deferred: false);
        foreach (var t in new[] { "session_locks", "sessions" })
        {
            using var w = c.CreateCommand();
            w.Transaction = tx;
            w.CommandText = $"DELETE FROM {t} WHERE username=$u COLLATE NOCASE";
            w.Parameters.AddWithValue("$u", username);
            w.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>Ends the session and frees the lock of its machine (another machine's lock stays), unless another window of the same
    /// account is still alive there: it sends heartbeats, so its token was seen within <see cref="LockExpiry"/>.</summary>
    public void End(SessionRow s, DateTimeOffset now)
    {
        using var c = db.Open();
        using var w = c.CreateCommand();
        w.CommandText = """
            DELETE FROM sessions WHERE token=$t;
            DELETE FROM session_locks WHERE username=$u AND machine_id=$m
                AND NOT EXISTS (SELECT 1 FROM sessions WHERE username=$u COLLATE NOCASE AND machine_id=$m AND last_seen>$l);
            """;
        w.Parameters.AddWithValue("$l", Ts(now - LockExpiry));
        w.Parameters.AddWithValue("$t", s.Token);
        w.Parameters.AddWithValue("$u", s.Username);
        w.Parameters.AddWithValue("$m", s.MachineId);
        w.ExecuteNonQuery();
    }
}
