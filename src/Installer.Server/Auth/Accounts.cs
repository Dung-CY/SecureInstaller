using System.Globalization;
using System.Security.Cryptography;
using Installer.Core;
using Installer.Core.Crypto;
using Installer.Core.Scanning;
using Installer.Core.Server;
using Installer.Server.Data;
using Microsoft.Data.Sqlite;

namespace Installer.Server.Auth;

public sealed record AccountRow(string Username, AccountRole Role, string? Unit, bool MustChange,
    string? WrappedSigningKeyB64 = null, string? SigningSaltB64 = null);

/// <summary>A refused login; Code is "bad", "locked" or "busy".</summary>
public sealed class LoginException(LoginRefusal refusal) : Exception(refusal.Message)
{
    public LoginRefusal Refusal { get; } = refusal;
}

public sealed class Accounts(ServerDb db)
{
    public const int MaxFailures = 5;
    public static readonly TimeSpan LockFor = TimeSpan.FromMinutes(15);

    static string Ts(DateTimeOffset t) => t.ToString("O", CultureInfo.InvariantCulture);
    static DateTimeOffset ParseTs(string s) => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture);

    public void Create(string username, AccountRole role, string? unit, string password, bool mustChange)
    {
        var salt = KeyDerivation.NewSalt();
        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO accounts(username, role, unit, pw_salt, pw_hash, must_change) VALUES($u,$r,$n,$s,$h,$m)";
        cmd.Parameters.AddWithValue("$u", username);
        cmd.Parameters.AddWithValue("$r", (int)role);
        cmd.Parameters.AddWithValue("$n", (object?)unit ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$s", salt);
        cmd.Parameters.AddWithValue("$h", KeyDerivation.DeriveKek(password, salt));
        cmd.Parameters.AddWithValue("$m", mustChange ? 1 : 0);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Creates the account, or updates its role, unit, password and must_change when the name exists.
    /// The signing key wrap goes with the old password (and with a role change away from Admin).</summary>
    public void Upsert(string username, AccountRole role, string? unit, string password, bool mustChange)
    {
        var salt = KeyDerivation.NewSalt();
        var hash = KeyDerivation.DeriveKek(password, salt);
        using var c = db.Open();
        using var tx = c.BeginTransaction(deferred: false);
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO accounts(username, role, unit, pw_salt, pw_hash, must_change) VALUES($u,$r,$n,$s,$h,$m) ON CONFLICT(username) DO UPDATE SET role=$r, unit=$n, pw_salt=$s, pw_hash=$h, must_change=$m, wrapped_signing_key=NULL, signing_salt=NULL";
        cmd.Parameters.AddWithValue("$u", username);
        cmd.Parameters.AddWithValue("$r", (int)role);
        cmd.Parameters.AddWithValue("$n", (object?)unit ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$s", salt);
        cmd.Parameters.AddWithValue("$h", hash);
        cmd.Parameters.AddWithValue("$m", mustChange ? 1 : 0);
        cmd.ExecuteNonQuery();
        // Old tokens carry the old role, so they end with the change.
        DeleteRows(c, tx, username, "sessions", "session_locks");
        tx.Commit();
    }

    static void DeleteRows(SqliteConnection c, SqliteTransaction tx, string username, params string[] tables)
    {
        foreach (var t in tables)
        {
            using var d = c.CreateCommand();
            d.Transaction = tx;
            // sessions.username has no NOCASE collation of its own, and account names are case-insensitive.
            d.CommandText = $"DELETE FROM {t} WHERE username=$u COLLATE NOCASE";
            d.Parameters.AddWithValue("$u", username);
            d.ExecuteNonQuery();
        }
    }

    /// <summary>Removes the account with its sessions, lock and lockout counters; false when there is no such account.</summary>
    public bool Delete(string username)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction(deferred: false);
        DeleteRows(c, tx, username, "sessions", "session_locks", "lockouts");
        using var d = c.CreateCommand();
        d.Transaction = tx;
        d.CommandText = "DELETE FROM accounts WHERE username=$u";
        d.Parameters.AddWithValue("$u", username);
        var gone = d.ExecuteNonQuery() > 0;
        tx.Commit();
        return gone;
    }

    /// <summary>Creates a Unit account (<see cref="UnitList.AccountName"/>) for each unit that has none yet, all with
    /// <paramref name="password"/> and must_change. The password is kept, hashed, for the units added later
    /// (<see cref="CreateNewUnits"/>). Returns the names created.</summary>
    public List<string> CreateUnits(IEnumerable<string> units, string password)
    {
        // One salt for the whole batch: the accounts share the password anyway, and one Argon2 run keeps the write lock short.
        var salt = KeyDerivation.NewSalt();
        var hash = KeyDerivation.DeriveKek(password, salt);
        using var c = db.Open();
        using var tx = c.BeginTransaction(deferred: false);
        using (var w = c.CreateCommand())
        {
            w.Transaction = tx;
            w.CommandText = "INSERT INTO settings(key, value) VALUES('unit_password', $v) ON CONFLICT(key) DO UPDATE SET value=$v";
            w.Parameters.AddWithValue("$v", Convert.ToBase64String(salt) + ":" + Convert.ToBase64String(hash));
            w.ExecuteNonQuery();
        }
        var created = InsertUnits(c, tx, units, salt, hash);
        tx.Commit();
        return created;
    }

    /// <summary>The accounts of units just added to the list, with the initial password set last; none while no password was ever set.</summary>
    public List<string> CreateNewUnits(IEnumerable<string> units)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction(deferred: false);
        using var q = c.CreateCommand();
        q.Transaction = tx;
        q.CommandText = "SELECT value FROM settings WHERE key='unit_password'";
        if ((q.ExecuteScalar() as string)?.Split(':') is not [var salt, var hash]) return new();
        var created = InsertUnits(c, tx, units, Convert.FromBase64String(salt), Convert.FromBase64String(hash));
        tx.Commit();
        return created;
    }

    static List<string> InsertUnits(SqliteConnection c, SqliteTransaction tx, IEnumerable<string> units, byte[] salt, byte[] hash)
    {
        var created = new List<string>();
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT OR IGNORE INTO accounts(username, role, unit, pw_salt, pw_hash, must_change) VALUES($u,$r,$n,$s,$h,1)";
        foreach (var unit in units)
        {
            var u = UnitList.AccountName(unit);
            if (u.Length == 0) continue;
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$u", u);
            cmd.Parameters.AddWithValue("$n", unit);
            cmd.Parameters.AddWithValue("$r", (int)AccountRole.Unit);
            cmd.Parameters.AddWithValue("$s", salt);
            cmd.Parameters.AddWithValue("$h", hash);
            if (cmd.ExecuteNonQuery() > 0) created.Add(u);
        }
        return created;
    }

    /// <summary>Stores the signing key wrapped with the account's password; false unless the account is an Admin.</summary>
    public bool SetSigningKey(string username, string wrappedB64, string saltB64)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction(deferred: false);
        using var w = c.CreateCommand();
        w.Transaction = tx;
        w.CommandText = "UPDATE accounts SET wrapped_signing_key=$w, signing_salt=$s WHERE username=$u AND role=" + (int)AccountRole.Admin;
        w.Parameters.AddWithValue("$w", wrappedB64);
        w.Parameters.AddWithValue("$s", saltB64);
        w.Parameters.AddWithValue("$u", username);
        var ok = w.ExecuteNonQuery() > 0;
        tx.Commit();
        return ok;
    }

    /// <summary>Every account with its live session lock (a lock without a heartbeat for <see cref="Sessions.LockExpiry"/> is not live).</summary>
    public List<AccountInfo> List(DateTimeOffset now)
    {
        using var c = db.Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT a.username, a.role, a.unit, a.must_change, a.wrapped_signing_key IS NOT NULL, l.machine, l.since, l.beat FROM accounts a LEFT JOIN session_locks l ON l.username = a.username ORDER BY a.username";
        using var r = q.ExecuteReader();
        var all = new List<AccountInfo>();
        while (r.Read())
        {
            LiveSessionInfo? s = null;
            if (!r.IsDBNull(7) && now - ParseTs(r.GetString(7)) < Sessions.LockExpiry)
                s = new(r.GetString(5), ParseTs(r.GetString(6)), ParseTs(r.GetString(7)));
            all.Add(new(r.GetString(0), (AccountRole)r.GetInt32(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetInt32(3) != 0, r.GetInt32(4) != 0, s));
        }
        return all;
    }

    public AccountRole? RoleOf(string username)
    {
        using var c = db.Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT role FROM accounts WHERE username=$u";
        q.Parameters.AddWithValue("$u", username);
        return q.ExecuteScalar() is long r ? (AccountRole)r : null;
    }

    public int AdminCount()
    {
        using var c = db.Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT COUNT(*) FROM accounts WHERE role=" + (int)AccountRole.Admin;
        return Convert.ToInt32(q.ExecuteScalar());
    }

    /// <summary>Checks the password for this (user, machine) pair; throws <see cref="LoginException"/> when bad or locked.</summary>
    public AccountRow Verify(string username, string password, string machineId, DateTimeOffset now)
    {
        using var c = db.Open();
        var expired = false;
        using (var q = c.CreateCommand())
        {
            q.CommandText = "SELECT failed, locked_until FROM lockouts WHERE username=$u AND machine_id=$m";
            q.Parameters.AddWithValue("$u", username);
            q.Parameters.AddWithValue("$m", machineId);
            using var r = q.ExecuteReader();
            if (r.Read())
            {
                if (!r.IsDBNull(1))
                {
                    var until = ParseTs(r.GetString(1));
                    if (until > now)
                        throw new LoginException(new("locked", string.Format(Strings.AccountLocked, until.ToLocalTime()), until));
                    expired = true;   // an expired lock starts a fresh count
                }
            }
        }

        if (expired)
        {
            using var d = c.CreateCommand();
            d.CommandText = "DELETE FROM lockouts WHERE username=$u AND machine_id=$m";
            d.Parameters.AddWithValue("$u", username);
            d.Parameters.AddWithValue("$m", machineId);
            d.ExecuteNonQuery();
        }

        AccountRow? row = null; byte[]? salt = null, hash = null;
        using (var q = c.CreateCommand())
        {
            q.CommandText = "SELECT username, role, unit, must_change, pw_salt, pw_hash, wrapped_signing_key, signing_salt FROM accounts WHERE username=$u";
            q.Parameters.AddWithValue("$u", username);
            using var r = q.ExecuteReader();
            if (r.Read())
            {
                var role = (AccountRole)r.GetInt32(1);
                var key = role == AccountRole.Admin && !r.IsDBNull(6) && !r.IsDBNull(7);
                row = new(r.GetString(0), role, r.IsDBNull(2) ? null : r.GetString(2), r.GetInt32(3) != 0,
                    key ? r.GetString(6) : null, key ? r.GetString(7) : null);
                salt = (byte[])r[4]; hash = (byte[])r[5];
            }
        }
        // Unknown names go through the same hash and counter so the answer does not reveal which accounts exist.
        var ok = CryptographicOperations.FixedTimeEquals(
            KeyDerivation.DeriveKek(password, salt ?? new byte[16]), hash ?? new byte[32]) && row != null;

        using var w = c.CreateCommand();
        if (ok)
        {
            w.CommandText = "DELETE FROM lockouts WHERE username=$u AND machine_id=$m";
            w.Parameters.AddWithValue("$u", username);
            w.Parameters.AddWithValue("$m", machineId);
            w.ExecuteNonQuery();
            return row!;
        }
        // One atomic statement: parallel wrong guesses cannot all write the same count.
        w.CommandText = "INSERT INTO lockouts(username, machine_id, failed, locked_until) VALUES($u,$m,1,NULL) ON CONFLICT(username, machine_id) DO UPDATE SET failed = failed + 1 RETURNING failed";
        w.Parameters.AddWithValue("$u", username);
        w.Parameters.AddWithValue("$m", machineId);
        var failed = Convert.ToInt32(w.ExecuteScalar());
        DateTimeOffset? lockedUntil = failed >= MaxFailures ? now + LockFor : null;
        if (lockedUntil is { } l)
        {
            using var lk = c.CreateCommand();
            lk.CommandText = "UPDATE lockouts SET locked_until=$l WHERE username=$u AND machine_id=$m";
            lk.Parameters.AddWithValue("$l", Ts(l));
            lk.Parameters.AddWithValue("$u", username);
            lk.Parameters.AddWithValue("$m", machineId);
            lk.ExecuteNonQuery();
        }
        if (lockedUntil is { } lu)
            throw new LoginException(new("locked", string.Format(Strings.AccountLocked, lu.ToLocalTime()), lu));
        throw new LoginException(new("bad", Strings.BadCredentials, null));
    }

    /// <summary>Sets a new password when <paramref name="current"/> is right and clears must_change. False when the current one is wrong.</summary>
    public bool ChangePassword(string username, string current, string next)
    {
        using var c = db.Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT pw_salt, pw_hash FROM accounts WHERE username=$u";
        q.Parameters.AddWithValue("$u", username);
        byte[] salt, hash;
        using (var r = q.ExecuteReader())
        {
            if (!r.Read()) return false;
            salt = (byte[])r[0]; hash = (byte[])r[1];
        }
        if (!CryptographicOperations.FixedTimeEquals(KeyDerivation.DeriveKek(current, salt), hash)) return false;
        var ns = KeyDerivation.NewSalt();
        using var w = c.CreateCommand();
        w.CommandText = "UPDATE accounts SET pw_salt=$s, pw_hash=$h, must_change=0 WHERE username=$u";
        w.Parameters.AddWithValue("$s", ns);
        w.Parameters.AddWithValue("$h", KeyDerivation.DeriveKek(next, ns));
        w.Parameters.AddWithValue("$u", username);
        w.ExecuteNonQuery();
        return true;
    }

    public bool GuestEnabled()
    {
        using var c = db.Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT value FROM settings WHERE key='guest'";
        return q.ExecuteScalar() as string == "1";
    }

    /// <summary>Turns guest login on or off; off also ends the guest sessions still open.</summary>
    public void SetGuest(bool enabled)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction(deferred: false);
        using var w = c.CreateCommand();
        w.Transaction = tx;
        w.CommandText = "INSERT INTO settings(key, value) VALUES('guest', $v) ON CONFLICT(key) DO UPDATE SET value=$v";
        w.Parameters.AddWithValue("$v", enabled ? "1" : "0");
        w.ExecuteNonQuery();
        if (!enabled)
        {
            using var d = c.CreateCommand();
            d.Transaction = tx;
            d.CommandText = "DELETE FROM sessions WHERE role=" + (int)AccountRole.Guest;
            d.ExecuteNonQuery();
        }
        tx.Commit();
    }
}
