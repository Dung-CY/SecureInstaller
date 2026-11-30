using Installer.Core.Scanning;
using Installer.Core.Server;
using Installer.Server.Auth;
using Installer.Server.Vault;

namespace Installer.Server.Admin;

/// <summary>Quản trị › Người dùng over the server: accounts (exactly one Admin), the Admin's wrapped signing key,
/// session locks (Gỡ khóa) and the guest switch. Admin-only.</summary>
public static class AccountAdminEndpoints
{
    const int MaxName = 128, MaxPassword = 256, MaxKeyChars = 4096;
    static readonly IResult Bad = Results.BadRequest();

    static bool BadText(string? s, int max) => string.IsNullOrWhiteSpace(s) || s.Length > max;

    static bool BadB64(string? s)
    {
        if (BadText(s, MaxKeyChars)) return true;
        try { Convert.FromBase64String(s!); return false; } catch (FormatException) { return true; }
    }

    public static void MapAccountAdmin(this WebApplication app)
    {
        var g = app.MapAdmin();

        g.MapGet("/accounts", (Accounts accounts, TimeProvider clock) => Results.Ok(accounts.List(clock.GetUtcNow())));

        g.MapPost("/accounts", (AccountPush? a, HttpContext ctx, Accounts accounts, ServerVault vault) =>
        {
            if (a is null || BadText(a.Username, MaxName) || string.IsNullOrEmpty(a.Password) || a.Password.Length > MaxPassword
                || a.Role is not (AccountRole.Admin or AccountRole.Centre or AccountRole.Unit)) return Bad;
            // Exactly one Admin: none is created or promoted, and the Admin's own password changes only through /api/password
            // (a reset here would orphan its signing key wrap).
            if (a.Role == AccountRole.Admin && accounts.AdminCount() > 0) return Bad;
            var existing = accounts.RoleOf(a.Username);
            // Like the portable vault: no self-demotion, and at least one admin always remains.
            if (existing == AccountRole.Admin
                && (string.Equals(a.Username, ctx.CurrentSession().Username, StringComparison.OrdinalIgnoreCase) || accounts.AdminCount() <= 1))
                return Bad;
            string? unit = null;   // only a Cán bộ đơn vị account belongs to a unit
            if (a.Role == AccountRole.Unit)
            {
                if (BadText(a.Unit, MaxName)) return Bad;
                // A Cán bộ đơn vị account needs a listed unit (stored in the list's spelling); an empty list disables the check, as everywhere.
                var units = vault.Full?.Units;
                unit = units is { Count: > 0 } ? UnitList.Match(units, a.Unit) : a.Unit?.Trim();
                if (BadText(unit, MaxName)) return Bad;
            }
            // A reset password always has to be changed at the next login.
            accounts.Upsert(a.Username, a.Role, unit, a.Password, a.MustChange || existing != null);
            return Results.NoContent();
        });

        g.MapDelete("/accounts/{username}", (string username, Accounts accounts) => accounts.RoleOf(username) switch
        {
            null => Results.NotFound(),
            AccountRole.Admin => Bad,
            _ => accounts.Delete(username) ? Results.NoContent() : Results.NotFound(),
        });

        g.MapPost("/accounts/units", (UnitAccountsRequest? r, Accounts accounts, ServerVault vault) =>
            r is null || string.IsNullOrEmpty(r.Password) || r.Password.Length > MaxPassword ? Bad
                : Results.Ok(new UnitAccountsResult(accounts.CreateUnits(vault.Full?.Units ?? new(), r.Password).ToArray())));

        // The key arrives already wrapped with the Admin's password (VaultPush, or the Admin after changing its own password).
        g.MapPut("/accounts/{username}/signing-key", (string username, SigningKeyPush? k, Accounts accounts) =>
            k is null || BadB64(k.WrappedB64) || BadB64(k.SaltB64) || !accounts.SetSigningKey(username, k.WrappedB64, k.SaltB64)
                ? Bad : Results.NoContent());

        g.MapPost("/sessions/{username}/release", (string username, Sessions sessions) =>
        {
            sessions.Release(username);
            return Results.NoContent();
        });

        g.MapGet("/settings/guest", (Accounts accounts) => Results.Ok(new GuestSetting(accounts.GuestEnabled())));

        g.MapPut("/settings/guest", (GuestSetting? s, Accounts accounts) =>
        {
            if (s is null) return Bad;
            accounts.SetGuest(s.Enabled);
            return Results.NoContent();
        });
    }
}
