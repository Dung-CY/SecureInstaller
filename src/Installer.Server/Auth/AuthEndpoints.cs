using Installer.Core;
using Installer.Core.Scanning;
using Installer.Core.Server;
using Installer.Server.Vault;

namespace Installer.Server.Auth;

public static class AuthEndpoints
{
    const string SessionKey = "session";

    public static SessionRow CurrentSession(this HttpContext ctx) => (SessionRow)ctx.Items[SessionKey]!;

    /// <summary>Endpoint group whose routes need a live bearer session (401 otherwise); later tasks map their routes on it.</summary>
    public static RouteGroupBuilder MapAuthorized(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api");
        g.AddEndpointFilter(async (ctx, next) =>
        {
            var sp = ctx.HttpContext.RequestServices;
            var h = ctx.HttpContext.Request.Headers.Authorization.ToString();
            var token = h.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? h[7..].Trim() : "";
            var s = token.Length == 0 ? null
                : sp.GetRequiredService<Sessions>().Resolve(token, sp.GetRequiredService<TimeProvider>().GetUtcNow());
            if (s is null) return Results.Unauthorized();
            // A temporary password opens nothing but the password change (and keeping the session alive or ending it).
            if (s.MustChange && ctx.HttpContext.Request.Path.Value?.ToLowerInvariant() is not ("/api/password" or "/api/logout" or "/api/heartbeat"))
                return Results.Json(new { code = "must_change" }, statusCode: StatusCodes.Status403Forbidden);
            ctx.HttpContext.Items[SessionKey] = s;
            return await next(ctx);
        });
        return g;
    }

    /// <summary>The /api/admin group: a live Admin session, 403 for every other role.</summary>
    public static RouteGroupBuilder MapAdmin(this IEndpointRouteBuilder app)
    {
        var g = app.MapAuthorized().MapGroup("/admin");
        g.AddEndpointFilter(async (ctx, next) =>
            ctx.HttpContext.CurrentSession().Role == AccountRole.Admin ? await next(ctx) : Results.StatusCode(StatusCodes.Status403Forbidden));
        return g;
    }

    static IResult Refused(LoginException e) => Results.Json(e.Refusal, statusCode: e.Refusal.Code switch
    {
        "locked" => StatusCodes.Status423Locked,
        "busy" => StatusCodes.Status409Conflict,
        _ => StatusCodes.Status401Unauthorized,
    });

    public static void MapAuth(this WebApplication app)
    {
        app.MapPost("/api/login", (LoginRequest r, Accounts accounts, Sessions sessions, ServerVault vault, TimeProvider clock) =>
        {
            var now = clock.GetUtcNow();
            try
            {
                var a = accounts.Verify(r.Username, r.Password, r.MachineId, now);
                // A unit taken off the list locks its account; adding the unit again opens it. An empty list disables the check, as everywhere.
                if (a.Role == AccountRole.Unit && vault.Full?.Units is { Count: > 0 } units && UnitList.Match(units, a.Unit) is null)
                    throw new LoginException(new("unit", string.Format(Strings.UnitLeftList, a.Unit), null));
                var token = sessions.Start(a.Username, a.Role, a.Unit, r.Machine, r.MachineId, now);
                return Results.Ok(new LoginResponse(token, a.Role, a.Unit, a.MustChange, a.WrappedSigningKeyB64, a.SigningSaltB64));
            }
            catch (LoginException e) { return Refused(e); }
        });

        app.MapPost("/api/login/guest", (GuestLoginRequest r, Accounts accounts, Sessions sessions, TimeProvider clock) =>
        {
            if (!accounts.GuestEnabled()) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var token = sessions.Start(Strings.GuestName, AccountRole.Guest, null, r.Machine, r.MachineId, clock.GetUtcNow());
            return Results.Ok(new LoginResponse(token, AccountRole.Guest, null, false));
        });

        var g = app.MapAuthorized();
        g.MapPost("/logout", (HttpContext ctx, Sessions sessions, TimeProvider clock) => { sessions.End(ctx.CurrentSession(), clock.GetUtcNow()); return Results.NoContent(); });
        g.MapPost("/heartbeat", (HttpContext ctx, Sessions sessions, TimeProvider clock) =>
        {
            return sessions.Beat(ctx.CurrentSession(), clock.GetUtcNow()) ? Results.NoContent() : Results.Unauthorized();
        });
        g.MapPost("/password", (ChangePasswordRequest r, HttpContext ctx, Accounts accounts) =>
            ctx.CurrentSession().Role != AccountRole.Guest && !string.IsNullOrWhiteSpace(r.Next) && accounts.ChangePassword(ctx.CurrentSession().Username, r.Current, r.Next)
                ? Results.NoContent() : Results.BadRequest());
    }
}
