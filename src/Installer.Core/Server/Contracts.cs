namespace Installer.Core.Server;

public sealed record LoginRequest(string Username, string Password, string Machine, string MachineId);
public sealed record GuestLoginRequest(string Machine, string MachineId);
public sealed record LoginResponse(string Token, AccountRole Role, string? Unit, bool MustChangePassword);
/// <summary>Code is "bad", "locked" or "busy".</summary>
public sealed record LoginRefusal(string Code, string Message, DateTimeOffset? Until);
public sealed record ChangePasswordRequest(string Current, string Next);
