using Installer.Core.Logging;

namespace Installer.Core.Server;

public sealed record LoginRequest(string Username, string Password, string Machine, string MachineId);
public sealed record GuestLoginRequest(string Machine, string MachineId);
public sealed record LoginResponse(string Token, AccountRole Role, string? Unit, bool MustChangePassword);
/// <summary>Code is "bad", "locked" or "busy".</summary>
public sealed record LoginRefusal(string Code, string Message, DateTimeOffset? Until);
public sealed record ChangePasswordRequest(string Current, string Next);
public sealed record CatalogPush(string HeaderJson, string HeaderSigB64, string SigningPublicKeyB64, Installer.Core.Model.Catalog Full);
public sealed record AccountPush(string Username, AccountRole Role, string? Unit, string Password, bool MustChange);
public sealed record LogUpload(string Id, LogEntry Entry);
public sealed record PendingDto(DateTimeOffset At, string Source, Installer.Core.Scanning.SystemMachine Machine, bool Edited);
public sealed record IgnoredDto(string Ids, DateTimeOffset At);
public sealed record RemovedDto(DateTimeOffset At, Installer.Core.Scanning.SystemMachine Machine);
public sealed record MasterBlob(string Json, string SigB64);
