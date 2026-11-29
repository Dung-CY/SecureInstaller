using System.Globalization;
using System.Security.Cryptography;
using Installer.Core;
using Installer.Core.Crypto;
using Installer.Core.Server;
using Installer.Server.Data;

namespace Installer.Server.Auth;

public sealed record AccountRow(string Username, AccountRole Role, string? Unit, bool MustChange);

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

    /// <summary>Checks the password for this (user, machine) pair; throws <see cref="LoginException"/> when bad or locked.</summary>
    public AccountRow Verify(string username, string password, string machineId, DateTimeOffset now)
    {
        using var c = db.Open();
        int failed = 0;
        using (var q = c.CreateCommand())
        {
            q.CommandText = "SELECT failed, locked_until FROM lockouts WHERE username=$u AND machine_id=$m";
            q.Parameters.AddWithValue("$u", username);
            q.Parameters.AddWithValue("$m", machineId);
            using var r = q.ExecuteReader();
            if (r.Read())
            {
                failed = r.GetInt32(0);
                if (!r.IsDBNull(1))
                {
                    var until = ParseTs(r.GetString(1));
                    if (until > now)
                        throw new LoginException(new("locked", string.Format(Strings.AccountLocked, until.ToLocalTime()), until));
                    failed = 0;   // an expired lock starts a fresh count
                }
            }
        }

        AccountRow? row = null; byte[]? salt = null, hash = null;
        using (var q = c.CreateCommand())
        {
            q.CommandText = "SELECT username, role, unit, must_change, pw_salt, pw_hash FROM accounts WHERE username=$u";
            q.Parameters.AddWithValue("$u", username);
            using var r = q.ExecuteReader();
            if (r.Read())
            {
                row = new(r.GetString(0), (AccountRole)r.GetInt32(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetInt32(3) != 0);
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
        failed++;
        DateTimeOffset? lockedUntil = failed >= MaxFailures ? now + LockFor : null;
        w.CommandText = "INSERT OR REPLACE INTO lockouts(username, machine_id, failed, locked_until) VALUES($u,$m,$f,$l)";
        w.Parameters.AddWithValue("$u", username);
        w.Parameters.AddWithValue("$m", machineId);
        w.Parameters.AddWithValue("$f", failed);
        w.Parameters.AddWithValue("$l", lockedUntil is { } l ? Ts(l) : DBNull.Value);
        w.ExecuteNonQuery();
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
}
